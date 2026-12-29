using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Infrastructure.Sqlite.Security;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence;

/// <summary>
/// Startup: load (or create) the device key, back up the database file if migrations are pending,
/// apply migrations, then run a quick integrity check. Never deletes the database; a move to another branch only renames it.
/// </summary>
public sealed partial class DatabaseInitializer(
    SqliteDatabaseOptions options,
    LocalDatabaseKeyProvider keyProvider,
    LocalConnectionStringProvider connectionStrings,
    ILocalKeyStore keyStore,
    IServiceProvider services,
    IClock clock,
    ILogger<DatabaseInitializer> logger)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var path = options.DatabasePath;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var exists = File.Exists(path);
        var key = await keyProvider.GetOrCreateAsync(exists, cancellationToken);
        connectionStrings.Set(path, key);

        // The device moves to another branch (docs/SPRINT-30.md): it starts as new and its old database stays beside the new one.
        if (await Backup.FreshStart.ApplyAsync(options, connectionStrings.ConnectionString, clock.UtcNow, cancellationToken))
        {
            LogPutAside(logger);
            exists = false;
        }

        // A restore chosen on the Backup screen (docs/SPRINT-09.md) is applied before anything opens the database.
        Backup.RestoreFiles.CleanWorkFolder(options);
        if (await Backup.RestoreFiles.ApplyAsync(options, connectionStrings.ConnectionString, keyStore, clock.UtcNow, cancellationToken))
        {
            LogRestoreApplied(logger);
            (services.GetService<Application.Abstractions.Security.IFieldProtector>() as FieldProtector)?.ForgetKeys();
            exists = true;
        }

        // Resolved only now: the context options read the keyed connection string, which exists only after Set.
        var contextFactory = services.GetRequiredService<IDbContextFactory<LocalDbContext>>();
        await using (var db = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            if (pending.Count > 0)
            {
                if (exists)
                {
                    await BackupAsync(db, cancellationToken);
                }

                LogMigrating(logger, pending.Count);
                await db.Database.MigrateAsync(cancellationToken);
            }

            var check = await db.Database.SqlQueryRaw<string>("PRAGMA quick_check").ToListAsync(cancellationToken);
            if (check is not ["ok"])
            {
                LogIntegrityFailed(logger, string.Join("; ", check.Take(5)));
                throw new InvalidOperationException("Local database integrity check failed. The database was not modified.");
            }
        }
    }

    private async Task BackupAsync(LocalDbContext db, CancellationToken ct)
    {
        // Flush WAL into the main file so a plain copy is complete, then release pooled handles.
        await db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);", ct);
        await db.Database.CloseConnectionAsync();
        SqliteConnection.ClearAllPools();

        var stamp = clock.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var backup = $"{options.DatabasePath}.{stamp}.bak";
        File.Copy(options.DatabasePath, backup, overwrite: false);
        LogBackedUp(logger, backup);

        var dir = Path.GetDirectoryName(options.DatabasePath)!;
        var old = Directory.GetFiles(dir, Path.GetFileName(options.DatabasePath) + ".*.bak")
            .OrderDescending(StringComparer.Ordinal)
            .Skip(options.BackupsToKeep);
        foreach (var file in old)
        {
            File.Delete(file);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying {Count} local database migration(s)")]
    private static partial void LogMigrating(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Local database backed up to {BackupPath} before migration")]
    private static partial void LogBackedUp(ILogger logger, string backupPath);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A backup file was restored into the local database (safety copy kept)")]
    private static partial void LogRestoreApplied(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The device moved to another branch; its old database was put aside")]
    private static partial void LogPutAside(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Local database integrity check failed: {Result}")]
    private static partial void LogIntegrityFailed(ILogger logger, string result);
}
