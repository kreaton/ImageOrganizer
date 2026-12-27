using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace ImageOrganizer.Core;

/// <summary>A file to hash. With an id, the hash is stored with that file in the database.</summary>
/// <param name="ModifiedUtc">When the file was modified as far as is known; no hash is stored for a file that the database has another time for.</param>
internal sealed record HashJob(string Path, long? Id, string ModifiedUtc);

/// <summary>Reads files to hash them (SHA-256), several at a time.</summary>
internal static class FileHashes
{
    /// <summary>
    /// The hashes of files that aren't in the database, by path and time modified, for as long as the app runs: comparing
    /// with a folder on a slow drive again needn't read it all again.
    /// </summary>
    private static readonly ConcurrentDictionary<(string, string), string> Unstored = new();

    /// <summary>The hash of a file that isn't in the database, if it was read before and hasn't changed since.</summary>
    public static string? ReadBefore(string path, string modifiedUtc) => Unstored.GetValueOrDefault((path, modifiedUtc));

    /// <summary>The hash of every file that could be read, by path, and how many were stored in the database.</summary>
    public static async Task<(IReadOnlyDictionary<string, string> Hashes, int Stored)> ReadAsync(string databasePath, IReadOnlyList<HashJob> files,
        int parallelism, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        if (files.Count == 0)
            return (new Dictionary<string, string>(), 0);

        using var connection = Schema.Open(databasePath);
        // Also stops the hashing when the hashes can't be stored, or it would wait for the writer forever.
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var hashes = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var toStore = Channel.CreateBounded<(long Id, string Hash, string Modified)>(1000);
        var stored = 0;
        var done = 0;
        var writer = Task.Run(async () =>
        {
            var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            // Only when the file is unchanged since the scan, or the hash would describe other contents.
            command.CommandText = "UPDATE files SET sha256 = @hash WHERE id = @id AND modified_utc = @modified";
            var hash = command.Parameters.Add("@hash", Microsoft.Data.Sqlite.SqliteType.Text);
            var id = command.Parameters.Add("@id", Microsoft.Data.Sqlite.SqliteType.Integer);
            var modified = command.Parameters.Add("@modified", Microsoft.Data.Sqlite.SqliteType.Text);
            var pending = 0;
            try
            {
                await foreach (var item in toStore.Reader.ReadAllAsync())
                {
                    command.Transaction = transaction;
                    hash.Value = item.Hash;
                    id.Value = item.Id;
                    modified.Value = item.Modified;
                    stored += command.ExecuteNonQuery();
                    if (++pending >= 200)
                    {
                        transaction.Commit();
                        transaction.Dispose();
                        transaction = connection.BeginTransaction();
                        pending = 0;
                    }
                }
            }
            catch
            {
                stopping.Cancel();
                throw;
            }
            finally
            {
                transaction.Commit();
                transaction.Dispose();
            }
        });

        try
        {
            await Parallel.ForEachAsync(files,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, parallelism), CancellationToken = stopping.Token },
                async (file, token) =>
                {
                    try
                    {
                        await using var stream = Extractor.OpenRead(file.Path);
                        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
                        hashes[file.Path] = hash;
                        if (file.Id is { } id)
                            await toStore.Writer.WriteAsync((id, hash, file.ModifiedUtc), token);
                        else
                            Unstored[(file.Path, file.ModifiedUtc)] = hash;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Gone or locked: it simply stays unhashed.
                    }
                    progress?.Report(new OperationProgress(Interlocked.Increment(ref done), files.Count, file.Path));
                });
        }
        finally
        {
            toStore.Writer.Complete();
            await writer;
        }
        return (hashes, stored);
    }
}
