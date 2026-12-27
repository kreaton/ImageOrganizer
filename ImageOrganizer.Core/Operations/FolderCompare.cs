using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ImageOrganizer.Core;

/// <summary>What a file here and one in the other folder must share to be the same.</summary>
[Flags]
public enum CompareBy
{
    None = 0,

    /// <summary>The same name, case ignored.</summary>
    Name = 1,

    Size = 2,

    /// <summary>The same date modified, to within 2 seconds, since some drives round it.</summary>
    Date = 4,

    /// <summary>
    /// The same SHA-256, whatever the rest is: certainly the same contents. Reads the files of equal size that have no hash yet.
    /// Without it nothing is read, and the files are only probably the same.
    /// </summary>
    Contents = 8,
}

/// <summary>What a comparison found. Every file compared is in one of the first three lists.</summary>
/// <param name="InBoth">Files here that the other folder has too; <see cref="FileRow.Other"/> is one of its copies.</param>
/// <param name="NotCompared">Files here that can't be told, with the reason in <see cref="FileRow.Note"/>.</param>
/// <param name="OnlyThere">Files in the other folder that none of the files compared is a copy of.</param>
/// <param name="UnreadThere">How many files in the other folder couldn't be compared.</param>
/// <param name="UnreadFolders">How many folders there couldn't be listed.</param>
public sealed record FolderComparison(string Folder, CompareBy By, List<FileRow> InBoth, List<FileRow> OnlyHere,
    List<FileRow> NotCompared, List<FileRow> OnlyThere, int UnreadThere, int UnreadFolders);

/// <summary>
/// Compares files in the database with another folder, to find those that are there too and can go here. The other folder
/// is listed on disk as it is now, so it needn't be scanned; when it is in the database, the hashes stored for it are used
/// and new ones are stored. The two sides never overlap: of files that are in both, only one side has them (see
/// <see cref="Compare"/>), and a file reached by two paths is never a copy of itself.
/// </summary>
public static class FolderCompare
{
    /// <summary>
    /// Compares the files that fit the filter with those in <paramref name="folder"/> and below it. Files in that folder
    /// don't count as files here, except those of a scanned folder that is itself inside it: they are then left out there,
    /// so that a folder can be compared with the rest of the folder it is in.
    /// </summary>
    /// <param name="readCloudFiles">Also read online-only files, which downloads them. Otherwise they are only compared by a stored hash.</param>
    public static async Task<FolderComparison> Compare(string databasePath, string folder, CompareBy by, FileFilter? filter = null,
        bool readCloudFiles = false, int parallelism = 4, IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (by == CompareBy.None)
            throw new ArgumentException("Choose at least one thing the files must share.", nameof(by));
        filter ??= new FileFilter();
        folder = Scanner.NormalizeRoot(folder);
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"The folder {folder} isn't there.");

        // ---- The two sides
        var inside = RootsInside(databasePath, folder, filter.RootId);
        var here = FileQuery.Find(databasePath, filter, limit: int.MaxValue, cancellationToken: cancellationToken).Rows
            .Where(f => !Scanner.IsInAny(f.Path, [folder]) || Scanner.IsInAny(f.Path, inside)).ToList();
        if (here.Count == 0)
            return new FolderComparison(folder, by, [], [], [], [], 0, 0);

        var there = new List<FoundFile>();
        var unread = new List<string>();
        foreach (var file in Scanner.Enumerate(folder, includeHidden: true, null, unread, skip: inside))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file.Size > 0 && !DatabaseLocation.IsDatabaseFile(file.Name) && !DatabaseLocation.IsSame(file.Path, databasePath))
                there.Add(file);
            if (there.Count % 1000 == 999)
                progress?.Report(new OperationProgress(0, 0, file.Path));
        }

        // ---- Matching
        var contents = by.HasFlag(CompareBy.Contents);
        var hashes = contents ? await Hashes(databasePath, folder, here, there, readCloudFiles, parallelism, progress, cancellationToken) : [];
        // By contents, a file there of the same size as one here that couldn't be read may be the same.
        var sizesHere = here.Select(f => f.Size).ToHashSet();
        var sizesThere = there.Select(f => f.Size).ToHashSet();
        var unreadable = contents ? there.Where(f => sizesHere.Contains(f.Size) && !hashes.ContainsKey(f.Path)).ToList() : [];
        var maybeThere = unreadable.Select(f => f.Size).ToHashSet();
        var copiesOf = contents ? ByHash(there, hashes) : ByProperties(there, by);

        var result = new FolderComparison(folder, by, [], [], [], [], unreadable.Count, unread.Count);
        var matched = unreadable.ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var file in here)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file.Size == 0)
            {
                Unknown("empty");
                continue;
            }
            if (contents)
            {
                if (!sizesThere.Contains(file.Size))
                {
                    result.OnlyHere.Add(file);
                    continue;
                }
                // Before looking at its hash, which is then of what it was.
                if (Changed(file.Path, file.Size, file.ModifiedUtc) is { } changed)
                {
                    Unknown(changed);
                    continue;
                }
                if (!hashes.ContainsKey(file.Path))
                {
                    Unknown(file.IsCloudFile && !readCloudFiles ? "online-only, so not read" : "can't be read");
                    continue;
                }
            }
            var copies = copiesOf(file);
            matched.UnionWith(copies);
            if (copies.Count == 0)
            {
                if (maybeThere.Contains(file.Size))
                    Unknown("a file of this size there couldn't be read");
                else
                    result.OnlyHere.Add(file);
            }
            else if (!contents && Changed(file.Path, file.Size, file.ModifiedUtc) is { } changed)
                Unknown(changed);
            else if (copies.FirstOrDefault(c => !IsSameFile(file.Path, c.Path)) is not { } copy)
                Unknown($"the same file as {copies[0].Path}");
            else
            {
                file.Other = copy.Path;
                file.OtherSize = copy.Size;
                file.OtherModifiedUtc = Schema.Utc(copy.ModifiedUtc);
                result.InBoth.Add(file);
            }

            void Unknown(string why)
            {
                file.Note = why;
                result.NotCompared.Add(file);
            }
        }

        var unmatched = there.Where(f => !matched.Contains(f)).ToList();
        result.OnlyThere.AddRange(Rows(databasePath, folder, unmatched));
        return result;
    }

    /// <summary>Finds the files with the same hash as a file here.</summary>
    private static Func<FileRow, IReadOnlyList<FoundFile>> ByHash(List<FoundFile> there, Dictionary<string, string> hashes)
    {
        var byHash = there.Where(f => hashes.ContainsKey(f.Path)).GroupBy(f => hashes[f.Path]).ToDictionary(g => g.Key, g => g.ToList());
        return file => byHash.GetValueOrDefault(hashes[file.Path]) ?? [];
    }

    /// <summary>Finds the files with the same name, size and date modified as a file here, or those of them that are asked for.</summary>
    private static Func<FileRow, IReadOnlyList<FoundFile>> ByProperties(List<FoundFile> there, CompareBy by)
    {
        // The date goes into the key in steps as long as it may differ, so a file that fits is in the same step or the next.
        var step = by.HasFlag(CompareBy.Date) ? DateTolerance.Ticks : 0;
        (string, long, long) Key(string name, long size, long modified) =>
            (by.HasFlag(CompareBy.Name) ? name.ToUpperInvariant() : "", by.HasFlag(CompareBy.Size) ? size : 0, modified);
        var byKey = there.GroupBy(f => Key(f.Name, f.Size, step == 0 ? 0 : f.ModifiedUtc.Ticks / step)).ToDictionary(g => g.Key, g => g.ToList());
        return file =>
        {
            if (step == 0)
                return byKey.GetValueOrDefault(Key(file.Name, file.Size, 0)) ?? [];
            if (Schema.ParseUtc(file.ModifiedUtc)?.Ticks is not { } modified)
                return [];
            var found = new List<FoundFile>();
            for (var at = modified / step - 1; at <= modified / step + 1; at++)
                if (byKey.TryGetValue(Key(file.Name, file.Size, at), out var files))
                    found.AddRange(files.Where(f => Math.Abs(f.ModifiedUtc.Ticks - modified) <= step));
            return found;
        };
    }

    private static readonly TimeSpan DateTolerance = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The files whose copy in the other folder is still there, and that are themselves as they were when they were compared.
    /// To be asked right before deleting: a comparison can be hours old.
    /// </summary>
    public static List<FileRow> StillInBoth(IEnumerable<FileRow> files) => files
        .Where(f => f.Other is { } other && Changed(f.Path, f.Size, f.ModifiedUtc) is null &&
                    Changed(other, f.OtherSize, f.OtherModifiedUtc) is null && !IsSameFile(f.Path, other))
        .ToList();

    /// <summary>Why a file isn't what is known of it any more, or null when it is.</summary>
    private static string? Changed(string path, long size, string? modifiedUtc)
    {
        try
        {
            var info = new FileInfo(path);
            return !info.Exists ? "no longer there: scan again"
                : info.Length != size || Schema.Utc(info.LastWriteTimeUtc) != modifiedUtc ? "changed since the scan: scan again"
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "can't be read";
        }
    }

    /// <summary>The scanned folders, or the one chosen, that are below the folder.</summary>
    private static List<string> RootsInside(string databasePath, string folder, long? rootId)
    {
        using var statistics = new Statistics(databasePath);
        return statistics.Roots().Where(r => rootId is null || r.Id == rootId).Select(r => r.Path)
            .Where(path => Scanner.IsInAny(path, [folder])).ToList();
    }

    /// <summary>
    /// The hash of every file that another on the other side has the same size as, by path. Those in the database that are
    /// unchanged are taken from it; the others are read, and stored when the file is in the database.
    /// </summary>
    private static async Task<Dictionary<string, string>> Hashes(string databasePath, string folder, List<FileRow> here, List<FoundFile> there,
        bool readCloudFiles, int parallelism, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var toHash = new List<HashJob>();
        var sizesHere = here.Select(f => f.Size).ToHashSet();
        var sizesThere = there.Select(f => f.Size).ToHashSet();

        void Add(string path, long? id, string modified, string? stored, bool cloud)
        {
            if (stored is not null)
                hashes[path] = stored;
            else if (readCloudFiles || !cloud)
                toHash.Add(new HashJob(path, id, modified));
        }

        foreach (var file in here.Where(f => f.Size > 0 && sizesThere.Contains(f.Size)))
            Add(file.Path, file.Id, file.ModifiedUtc ?? "", file.Sha256, file.IsCloudFile);

        var known = Known(databasePath, folder);
        foreach (var file in there.Where(f => sizesHere.Contains(f.Size)))
        {
            var modified = Schema.Utc(file.ModifiedUtc);
            var row = known.TryGetValue(file.Path, out var k) && k.Size == file.Size && k.Modified == modified ? k : null;
            Add(file.Path, row?.Id, modified, row is null ? FileHashes.ReadBefore(file.Path, modified) : row.Sha256, Extractor.IsCloudFile(file.Attributes));
        }

        var (read, _) = await FileHashes.ReadAsync(databasePath, toHash, parallelism, progress, cancellationToken);
        foreach (var (path, hash) in read)
            hashes[path] = hash;
        return hashes;
    }

    private sealed record KnownFile(long Id, long Size, string? Modified, string? Sha256);

    /// <summary>What the database has of the files in a folder and below it, by path.</summary>
    private static Dictionary<string, KnownFile> Known(string databasePath, string folder)
    {
        var known = new Dictionary<string, KnownFile>(StringComparer.OrdinalIgnoreCase);
        using var connection = Schema.OpenReadOnly(databasePath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, id, size, modified_utc, sha256 FROM files WHERE path LIKE @below ESCAPE '\\'";
        command.Parameters.AddWithValue("@below", FileQuery.Escape(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar) + "%");
        using var r = command.ExecuteReader();
        while (r.Read())
            known[r.GetString(0)] = new KnownFile(r.GetInt64(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4));
        return known;
    }

    /// <summary>Files on disk as the lists show them: with all that is known when they are in the database.</summary>
    private static List<FileRow> Rows(string databasePath, string folder, List<FoundFile> files)
    {
        var known = Known(databasePath, folder);
        using var connection = Schema.OpenReadOnly(databasePath);
        var scanned = FileQuery.ByIds(connection, files.Where(f => known.ContainsKey(f.Path)).Select(f => known[f.Path].Id).ToList())
            .ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        // Files that aren't in the database get ids that no file there has.
        return files.Select((f, i) => scanned.GetValueOrDefault(f.Path) ?? new FileRow
        {
            Id = -1 - i,
            Path = f.Path,
            Directory = f.Directory,
            Name = f.Name,
            Extension = FileKinds.ExtensionOf(f.Name),
            Kind = FileKinds.Of(FileKinds.ExtensionOf(f.Name)),
            Size = f.Size,
            CreatedUtc = Schema.Utc(f.CreatedUtc),
            ModifiedUtc = Schema.Utc(f.ModifiedUtc),
            BestDate = Schema.Local(f.ModifiedUtc.ToLocalTime()),
            BestDateSource = PhotoDate.FileModifiedSource,
            Attributes = (int)f.Attributes,
        }).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---------------------------------------------------------------- one file by two paths

    /// <summary>
    /// Whether two paths lead to one file: through a mapped drive, a network share of this PC, a link, or a hard link. Deleting
    /// one of them could then take the only copy, so when it can't be told they count as one.
    /// </summary>
    internal static bool IsSameFile(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase) || Identity(a) is not { } first || Identity(b) is not { } second || first == second;

    private static (uint Volume, ulong File)? Identity(string path)
    {
        // Asks for no access to the contents, so an online-only file isn't downloaded.
        using var handle = CreateFile(@"\\?\" + (path.StartsWith(@"\\", StringComparison.Ordinal) ? @"UNC\" + path[2..] : path),
            0, 7 /* share read, write, delete */, IntPtr.Zero, 3 /* open existing */, 0, IntPtr.Zero);
        return !handle.IsInvalid && GetFileInformationByHandle(handle, out var info)
            ? (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow)
            : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}
