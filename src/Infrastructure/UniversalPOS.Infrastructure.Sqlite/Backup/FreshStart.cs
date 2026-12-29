using System.Globalization;
using Microsoft.Data.Sqlite;
using UniversalPOS.Application.Devices;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Infrastructure.Sqlite.Backup;

/// <summary>
/// Puts the database of a device that moves to another branch aside as <c>universalpos.db.moved-TIME.kept</c>, with the same key.
/// It holds the old counter's receipts journal, so it is never pruned.
/// </summary>
internal sealed class FreshStart(SqliteDatabaseOptions options) : IFreshStart
{
    private const int Tries = 20;

    public Task RequestAsync(CancellationToken cancellationToken = default) =>
        File.WriteAllTextAsync(options.FreshStartMarkerPath, "1", cancellationToken);

    /// <summary>True when a database was put aside. Can be repeated after a crash: the marker goes last.</summary>
    public static async Task<bool> ApplyAsync(SqliteDatabaseOptions options, string connectionString, DateTimeOffset now, CancellationToken ct)
    {
        if (!File.Exists(options.FreshStartMarkerPath))
        {
            return false;
        }

        var db = options.DatabasePath;
        var moved = File.Exists(db);
        if (moved)
        {
            // Fold the write-ahead log into the file, so the one file is complete.
            await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder(connectionString) { Pooling = false }.ToString()))
            {
                await connection.OpenAsync(ct);
                await BackupArchive.ExecAsync(connection, "PRAGMA wal_checkpoint(TRUNCATE);", ct);
            }

            var stamp = now.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            await MoveAsync(db, $"{db}.moved-{stamp}.kept", ct);
        }

        // A log left beside the file would be read into the new database. It is kept under the old file's name instead.
        foreach (var side in new[] { "-wal", "-shm", "-journal" })
        {
            if (File.Exists(db + side))
            {
                var kept = Directory.GetFiles(options.DatabaseDirectory, Path.GetFileName(db) + ".moved-*.kept").Order(StringComparer.Ordinal).LastOrDefault();
                await MoveAsync(db + side, (kept ?? db + ".moved-unknown.kept") + side, ct);
            }
        }

        File.Delete(options.FreshStartMarkerPath);
        return moved;
    }

    /// <summary>On Windows a background read may still hold the file for a moment.</summary>
    private static async Task MoveAsync(string from, string to, CancellationToken ct)
    {
        for (var i = 1; ; i++)
        {
            try
            {
                SqliteConnection.ClearAllPools();
                File.Move(from, to);
                return;
            }
            catch (IOException) when (i < Tries)
            {
                await Task.Delay(250, ct);
            }
        }
    }
}
