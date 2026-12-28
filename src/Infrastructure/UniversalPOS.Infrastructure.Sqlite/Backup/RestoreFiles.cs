using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Backup;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Security;

namespace UniversalPOS.Infrastructure.Sqlite.Backup;

/// <summary>
/// Files of a restore: staged next to the database by <see cref="OpenedBackup.StageRestoreAsync"/>, applied by
/// <see cref="DatabaseInitializer"/> before the database is opened. Applying keeps a safety copy of the replaced database
/// and its field key, and can be repeated after a crash (each step checks whether it was already done).
/// </summary>
internal static class RestoreFiles
{
    public const string SafetyCopyPattern = ".before-restore-*.safe";
    public const int SafetyCopiesToKeep = 3;

    public static bool IsPending(SqliteDatabaseOptions options) => File.Exists(options.RestoreMarkerPath);

    public static void ClearStaged(SqliteDatabaseOptions options)
    {
        foreach (var file in new[] { options.RestoreMarkerPath, options.RestoreDatabasePath, options.RestoreDatabasePath + ".tmp" })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        if (Directory.Exists(options.RestorePhotosDirectory))
        {
            Directory.Delete(options.RestorePhotosDirectory, recursive: true);
        }
    }

    /// <summary>Applies a staged restore. Returns true when one was applied.</summary>
    public static async Task<bool> ApplyAsync(SqliteDatabaseOptions options, string currentConnectionString, ILocalKeyStore keyStore,
        DateTimeOffset now, CancellationToken ct)
    {
        if (!IsPending(options))
        {
            return false;
        }

        var db = options.DatabasePath;
        if (File.Exists(options.RestoreDatabasePath))
        {
            if (File.Exists(db))
            {
                // Fold the write-ahead log into the file so the safety copy is complete, then let go of every handle.
                await using (var connection = new SqliteConnection(currentConnectionString))
                {
                    await connection.OpenAsync(ct);
                    await BackupArchive.ExecAsync(connection, "PRAGMA wal_checkpoint(TRUNCATE);", ct);
                }

                SqliteConnection.ClearAllPools();
                var stamp = now.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
                File.Copy(db, $"{db}.before-restore-{stamp}.safe", overwrite: true);
                PruneSafetyCopies(options);
            }

            foreach (var side in new[] { db + "-wal", db + "-shm", db + "-journal" })
            {
                if (File.Exists(side))
                {
                    File.Delete(side);
                }
            }

            File.Move(options.RestoreDatabasePath, db, overwrite: true);
            // Open the restored file once on its own (unpooled) connection: proves the device key opens it and puts it back in WAL mode.
            await using (var probe = new SqliteConnection(new SqliteConnectionStringBuilder(currentConnectionString) { Pooling = false }.ToString()))
            {
                await probe.OpenAsync(ct);
                await BackupArchive.ExecAsync(probe, "PRAGMA journal_mode = WAL;", ct);
            }
        }

        var pendingKey = await keyStore.GetAsync(OpenedBackup.PendingFieldKeyName, ct);
        if (!string.IsNullOrEmpty(pendingKey))
        {
            var current = await keyStore.GetAsync(FieldProtector.KeyName, ct);
            if (!string.IsNullOrEmpty(current) && current != pendingKey)
            {
                await keyStore.SetAsync(FieldProtector.KeyName + ".before-restore", current, ct);
            }

            await keyStore.SetAsync(FieldProtector.KeyName, pendingKey, ct);
        }

        await keyStore.SetAsync(OpenedBackup.PendingFieldKeyName, string.Empty, ct);

        if (Directory.Exists(options.RestorePhotosDirectory))
        {
            Directory.CreateDirectory(options.Photos);
            foreach (var photo in Directory.GetFiles(options.RestorePhotosDirectory))
            {
                File.Move(photo, Path.Combine(options.Photos, Path.GetFileName(photo)), overwrite: true);
            }

            Directory.Delete(options.RestorePhotosDirectory, recursive: true);
        }

        File.Move(options.RestoreMarkerPath, options.RestoredMarkerPath, overwrite: true);
        return true;
    }

    public static async Task WriteJsonAtomicallyAsync<T>(string path, T value, CancellationToken ct)
    {
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(value, BackupArchive.Json), ct);
        File.Move(temp, path, overwrite: true);
    }

    public static async Task<T?> ReadJsonAsync<T>(string path, CancellationToken ct) where T : class =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(await File.ReadAllBytesAsync(path, ct), BackupArchive.Json) : null;

    /// <summary>Leftovers of an interrupted backup or restore (the work folder holds only encrypted data and photos).</summary>
    public static void CleanWorkFolder(SqliteDatabaseOptions options)
    {
        if (Directory.Exists(options.BackupWork))
        {
            foreach (var folder in Directory.GetDirectories(options.BackupWork))
            {
                BackupArchive.DeleteFolder(folder);
            }
        }
    }

    private static void PruneSafetyCopies(SqliteDatabaseOptions options)
    {
        var dir = options.DatabaseDirectory;
        var old = Directory.GetFiles(dir, Path.GetFileName(options.DatabasePath) + SafetyCopyPattern)
            .OrderDescending(StringComparer.Ordinal)
            .Skip(SafetyCopiesToKeep);
        foreach (var file in old)
        {
            File.Delete(file);
        }
    }
}

/// <summary>The applied restore's last step, and the "copy master data" clean-up, over the live database.</summary>
internal sealed class RestoreState(SqliteDatabaseOptions options, LocalConnectionStringProvider connectionStrings) : IRestoreState
{
    /// <summary>
    /// Tables kept by "copy master data": the business, stores, devices, users and roles, the catalog and prices, customers,
    /// suppliers, SC/PWD beneficiaries and settings. Every other table (sales, stock ledger, cash, readings, series,
    /// e-journal, ledgers, audit trail, sync queue, and any table added later) is emptied, so nothing of the source terminal
    /// can be issued twice.
    /// </summary>
    internal static readonly IReadOnlySet<string> MasterDataTables = new HashSet<string>(StringComparer.Ordinal)
    {
        "__EFMigrationsHistory", "app_settings", "business_settings", "tenants", "business_profiles", "branches", "devices",
        "users", "user_branches", "user_roles", "roles", "role_permissions",
        "units", "categories", "brands", "tax_categories", "tax_rates", "price_lists", "products", "product_units", "product_barcodes",
        "product_prices", "product_price_breaks", "menu_availability", "stock_balances",
        "customers", "suppliers", "discount_beneficiaries",
    };

    public Task<PendingRestore?> GetAppliedAsync(CancellationToken cancellationToken = default) =>
        RestoreFiles.ReadJsonAsync<PendingRestore>(options.RestoredMarkerPath, cancellationToken);

    public Task MarkFinishedAsync(CancellationToken cancellationToken = default)
    {
        if (File.Exists(options.RestoredMarkerPath))
        {
            File.Delete(options.RestoredMarkerPath);
        }

        return Task.CompletedTask;
    }

    public async Task ClearTerminalRecordsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionStrings.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await BackupArchive.ExecAsync(connection, "PRAGMA foreign_keys = OFF;", cancellationToken);
        try
        {
            var tables = new List<string>();
            await using (var list = connection.CreateCommand())
            {
                list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
                await using var reader = await list.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    tables.Add(reader.GetString(0));
                }
            }

            // Append-only tables refuse DELETE through triggers. This is a brand-new terminal that must not carry the source's
            // records at all, so their triggers are lifted for the clean-up and put back exactly as they were, in one transaction.
            var triggers = new List<(string Name, string Sql)>();
            await using (var list = connection.CreateCommand())
            {
                list.CommandText = "SELECT name, sql FROM sqlite_master WHERE type = 'trigger' AND sql IS NOT NULL;";
                await using var reader = await list.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    triggers.Add((reader.GetString(0), reader.GetString(1)));
                }
            }

            await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
            async Task RunAsync(string sql)
            {
                await using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var trigger in triggers)
            {
                await RunAsync($"DROP TRIGGER \"{Quote(trigger.Name)}\";");
            }

            foreach (var table in tables.Where(t => !MasterDataTables.Contains(t)))
            {
                await RunAsync($"DELETE FROM \"{Quote(table)}\";");
            }

            foreach (var trigger in triggers)
            {
                await RunAsync(trigger.Sql + ";");
            }

            await using (var stock = connection.CreateCommand())
            {
                // Quantities and costs belong to the source terminal's ledger; reorder levels are settings and stay.
                stock.Transaction = tx;
                stock.CommandText = "UPDATE stock_balances SET on_hand = 0, average_cost = 0, value = 0, movement_count = 0, row_version = row_version + 1;";
                await stock.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var settings = connection.CreateCommand())
            {
                settings.Transaction = tx;
                settings.CommandText = "DELETE FROM app_settings WHERE key LIKE 'cloud.%' OR key LIKE 'backup.%' OR key LIKE 'sync.stock%' OR key = $moved;";
                settings.Parameters.AddWithValue("$moved", AppSettingKeys.DeviceMovedAt);
                await settings.ExecuteNonQueryAsync(cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);
        }
        finally
        {
            await BackupArchive.ExecAsync(connection, "PRAGMA foreign_keys = ON;", cancellationToken);
        }
    }

    private static string Quote(string name) => name.Replace("\"", "\"\"", StringComparison.Ordinal);

    public async Task<string> SavePhotoAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        Directory.CreateDirectory(options.Photos);
        var name = $"{Guid.CreateVersion7():N}.jpg";
        await File.WriteAllBytesAsync(Path.Combine(options.Photos, name), content, cancellationToken);
        return name;
    }
}

/// <summary>The automatic-backup passphrase in the device's secure storage (Android Keystore / Windows DPAPI).</summary>
internal sealed class BackupSecretStore(ILocalKeyStore keyStore) : IBackupSecretStore
{
    public const string KeyName = "universalpos.backup.passphrase.v1";

    public async Task<string?> GetPassphraseAsync(CancellationToken cancellationToken = default) =>
        await keyStore.GetAsync(KeyName, cancellationToken) is { Length: > 0 } value ? value : null;

    public Task SetPassphraseAsync(string? passphrase, CancellationToken cancellationToken = default) =>
        keyStore.SetAsync(KeyName, passphrase ?? string.Empty, cancellationToken);
}
