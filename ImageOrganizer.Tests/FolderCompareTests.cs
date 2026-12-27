using System.Diagnostics;
using ImageOrganizer.Core;

namespace ImageOrganizer.Tests;

public sealed class FolderCompareTests : IDisposable
{
    private readonly TestFolder _test = new();
    private string Other => Path.Combine(_test.Folder, "other");

    public FolderCompareTests() => Directory.CreateDirectory(Other);

    public void Dispose() => _test.Dispose();

    private string WriteOther(string relative, string text)
    {
        var path = Path.Combine(Other, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static IEnumerable<string> Names(IEnumerable<FileRow> files) => files.Select(f => f.Name).Order(StringComparer.Ordinal);

    private Task<ScanResult> ScanFolder(string folder) => Scanner.RunAsync(new ScanOptions(folder, _test.Database) { Parallelism = 2 });

    private Task<FolderComparison> Compare(CompareBy by = CompareBy.Contents, FileFilter? filter = null, string? folder = null) =>
        FolderCompare.Compare(_test.Database, folder ?? Other, by, filter);

    [Fact]
    public async Task Files_are_sorted_into_both_only_here_and_only_there()
    {
        _test.Write("a.txt", "same content");
        _test.Write("b.txt", "diff content");      // same size, other contents
        _test.Write("c.txt", "a size of its own");
        _test.Write("empty.txt", "");
        await _test.Scan();
        var copy = WriteOther(@"deep\renamed.txt", "same content");
        WriteOther("b.txt", "DIFF CONTENT");
        WriteOther("new.txt", "yet another size, there only");
        WriteOther("empty.txt", "");

        var found = await Compare();
        Assert.Equal(copy, Assert.Single(found.InBoth).Other);
        Assert.Equal("a.txt", found.InBoth[0].Name);
        Assert.Equal(["b.txt", "c.txt"], Names(found.OnlyHere));
        Assert.Equal(["b.txt", "new.txt"], Names(found.OnlyThere));
        Assert.Equal("empty.txt", Assert.Single(found.NotCompared).Name);
        // Only files with a size in common are read, and those in the database keep their hash.
        Assert.Equal(["a.txt", "b.txt"], Names(_test.Rows().Where(r => r.Sha256 is not null)));

        var quick = await Compare(CompareBy.Name | CompareBy.Size);
        Assert.Equal(["b.txt"], Names(quick.InBoth)); // which is why it is only probable
        Assert.Equal(["a.txt", "c.txt"], Names(quick.OnlyHere));
        Assert.Equal(["new.txt", "renamed.txt"], Names(quick.OnlyThere));
    }

    [Fact]
    public async Task A_folder_in_the_same_database_is_never_on_both_sides()
    {
        _test.Write("a.txt", "one");
        _test.Write("a copy.txt", "one");
        WriteOther("b.txt", "one");
        WriteOther("b copy.txt", "one");
        await _test.Scan();
        await ScanFolder(Other);

        var found = await Compare();
        Assert.Equal(["a copy.txt", "a.txt"], Names(found.InBoth));
        Assert.All(found.InBoth, f => Assert.StartsWith(Other, f.Other));
        Assert.Equal(4, _test.Count("SELECT COUNT(*) FROM files WHERE sha256 IS NOT NULL"));

        // The other way round, and a folder with itself.
        Assert.Equal(["b copy.txt", "b.txt"], Names((await Compare(folder: _test.Source)).InBoth));
        var root = _test.Count("SELECT id FROM roots WHERE path LIKE '%other'");
        var itself = await Compare(filter: new FileFilter { RootId = root });
        Assert.Empty(itself.InBoth.Concat(itself.OnlyHere).Concat(itself.OnlyThere));
    }

    [Fact]
    public async Task Stored_hashes_are_used_only_while_the_file_is_unchanged()
    {
        var here = _test.Write("a.txt", "one");
        var there = WriteOther("b.txt", "one");
        await _test.Scan();
        await ScanFolder(Other);
        Assert.Single((await Compare()).InBoth);

        File.WriteAllText(there, "two");
        File.SetLastWriteTimeUtc(there, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("a.txt", Assert.Single((await Compare()).OnlyHere).Name);

        File.WriteAllText(here, "two");
        File.SetLastWriteTimeUtc(here, DateTime.UtcNow.AddMinutes(1));
        var found = await Compare();
        Assert.Empty(found.InBoth);
        Assert.Contains("changed", Assert.Single(found.NotCompared).Note);
    }

    [Fact]
    public async Task A_folder_can_be_compared_with_the_one_around_it()
    {
        var part = Path.Combine(Other, "part");
        WriteOther(@"part\a.txt", "one");
        WriteOther(@"part\again.txt", "one");
        WriteOther(@"part\only.txt", "three");
        await ScanFolder(part);

        Assert.Empty((await Compare()).InBoth); // two copies in the part itself don't count
        WriteOther(@"rest\a.txt", "one");
        var found = await Compare();
        Assert.Equal(["a.txt", "again.txt"], Names(found.InBoth));
        Assert.All(found.InBoth, f => Assert.Contains(@"\rest\", f.Other));

        // A folder inside a scanned one is the other side only.
        _test.Write(@"keep\x.txt", "seven");
        _test.Write("y.txt", "seven");
        await _test.Scan();
        Assert.Equal(["y.txt"], Names((await Compare(folder: Path.Combine(_test.Source, "keep"))).InBoth));
    }

    [Fact]
    public async Task Only_files_that_fit_the_filter_are_compared()
    {
        _test.Write("a.txt", "one");
        _test.Write("a.log", "one");
        await _test.Scan();
        WriteOther("b.txt", "one");
        Assert.Equal(["a.log"], Names((await Compare(filter: new FileFilter { Extensions = "log" })).InBoth));
    }

    [Fact]
    public async Task One_file_by_two_paths_is_not_its_own_copy()
    {
        var file = _test.Write("a.txt", "one");
        await _test.Scan();

        // A folder link, as a mapped drive would be.
        var link = Path.Combine(_test.Folder, "link");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{_test.Source}\"") { CreateNoWindow = true })!)
            await mklink.WaitForExitAsync();
        Assert.True(File.Exists(Path.Combine(link, "a.txt")));
        try
        {
            foreach (var by in Enum.GetValues<CompareBy>().Where(b => b != CompareBy.None))
            {
                var found = await Compare(by, folder: link);
                Assert.Empty(found.InBoth);
                Assert.StartsWith("the same file as", Assert.Single(found.NotCompared).Note);
            }
            Assert.True(FolderCompare.IsSameFile(file, Path.Combine(link, "a.txt")));
        }
        finally
        {
            Directory.Delete(link); // the link only
        }
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task Nothing_is_removed_once_its_copy_is_gone_or_changed()
    {
        foreach (var name in new[] { "a", "b", "c", "d" })
        {
            _test.Write(name + ".txt", "contents " + name);
            WriteOther(name + ".txt", "contents " + name);
        }
        await _test.Scan();
        var files = (await Compare()).InBoth;
        Assert.Equal(4, FolderCompare.StillInBoth(files).Count);

        File.Delete(Path.Combine(Other, "a.txt"));
        File.WriteAllText(Path.Combine(Other, "b.txt"), "something longer");
        File.WriteAllText(Path.Combine(_test.Source, "c.txt"), "edited here since");
        Assert.Equal(["d.txt"], Names(FolderCompare.StillInBoth(files)));
    }

    [Fact]
    public async Task Files_are_matched_by_any_mix_of_name_size_and_date()
    {
        var noon = new DateTime(2024, 5, 11, 12, 0, 0, DateTimeKind.Utc);
        string There(string name, string text, DateTime modified)
        {
            var path = WriteOther(name, text);
            File.SetLastWriteTimeUtc(path, modified);
            return path;
        }
        _test.Write("all.txt", "11", noon.AddMilliseconds(1500));
        _test.Write("size.txt", "4444", noon.AddHours(2));
        _test.Write("date.txt", "666666", noon.AddHours(4));
        _test.Write("name.txt", "88888888", noon.AddHours(6));
        await _test.Scan();
        There("ALL.txt", "22", noon.AddMilliseconds(3400));     // a rounded date
        There("other size.txt", "5555", noon.AddHours(3));
        There("other date.txt", "7777777", noon.AddHours(4).AddSeconds(-1));
        There("name.txt", "999999999", noon.AddHours(7));

        async Task Finds(CompareBy by, params string[] names)
        {
            var found = await Compare(by);
            Assert.Equal(names.Order(StringComparer.Ordinal), Names(found.InBoth));
            Assert.Equal(4 - names.Length, found.OnlyHere.Count);
            Assert.Equal(4 - names.Length, found.OnlyThere.Count);
            Assert.Equal(names.Length, FolderCompare.StillInBoth(found.InBoth).Count); // also when the sizes differ
        }
        await Finds(CompareBy.Name | CompareBy.Size | CompareBy.Date, "all.txt");
        await Finds(CompareBy.Name | CompareBy.Date, "all.txt");
        await Finds(CompareBy.Name, "all.txt", "name.txt");
        await Finds(CompareBy.Size, "all.txt", "size.txt");
        await Finds(CompareBy.Date, "all.txt", "date.txt");
        await Finds(CompareBy.Contents);

        File.SetLastWriteTimeUtc(Path.Combine(Other, "ALL.txt"), noon.AddSeconds(4)); // 2.5 seconds apart
        await Finds(CompareBy.Name | CompareBy.Size | CompareBy.Date);
        await Assert.ThrowsAsync<ArgumentException>(() => Compare(CompareBy.None));
    }

    [Fact]
    public async Task A_copy_that_cannot_be_read_is_not_taken_for_a_difference()
    {
        _test.Write("a.txt", "one");
        await _test.Scan();
        var locked = WriteOther("b.txt", "one");
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var found = await Compare();
            Assert.Equal(1, found.UnreadThere);
            Assert.Empty(found.OnlyHere);
            Assert.Empty(found.OnlyThere);
            Assert.Single(found.NotCompared);
        }
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => Compare(folder: Path.Combine(_test.Folder, "nowhere")));
    }
}
