using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using UniversalPOS.Application.Backup;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;
using UniversalPOS.Infrastructure.Sqlite.Security;

namespace UniversalPOS.Infrastructure.Sqlite.Backup;

/// <summary>
/// The single-file backup over the encrypted SQLite database (docs/SPRINT-09.md). Content, after the
/// <see cref="BackupCrypto"/> layer: a length-prefixed JSON block (manifest, the snapshot's database key, the
/// field-encryption key) followed by a zip with <c>data.db</c> (a SQLCipher copy under its own random key) and
/// <c>photos/</c>. When opened, only the zip is written to the private work folder; the keys stay in memory.
/// </summary>
internal sealed class BackupArchive(
    SqliteDatabaseOptions options,
    LocalConnectionStringProvider connectionStrings,
    ILocalKeyStore keyStore) : IBackupArchive
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    internal sealed record Secrets(BackupManifest Manifest, string DatabaseKey, string? FieldKey);

    public async Task<BackupManifest> WriteAsync(Stream output, string passphrase, BackupSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(source);
        BackupHandler.CheckPassphrase(passphrase);
        var work = NewWorkFolder();
        try
        {
            var snapshot = Path.Combine(work, "data.db");
            var snapshotKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            await SnapshotAsync(snapshot, snapshotKey, cancellationToken);
            var facts = await ReadFactsAsync(snapshot, snapshotKey, cancellationToken);
            var photos = Directory.Exists(options.Photos)
                ? Directory.GetFiles(options.Photos).Where(f => !Path.GetFileName(f).StartsWith('.')).Order(StringComparer.Ordinal).ToList()
                : [];
            var manifest = new BackupManifest(BackupCrypto.FormatVersion, source.Kind, source.CreatedAt, source.AppVersion, facts.LastMigration,
                source.TenantId, source.BusinessName, source.BranchId, source.BranchName, source.DeviceId, source.DeviceName, source.BirRegistered,
                source.Series, facts.Products, facts.Customers, facts.Sales, photos.Count, new FileInfo(snapshot).Length);
            var fieldKey = await keyStore.GetAsync(FieldProtector.KeyName, cancellationToken);

            await using var encrypted = await BackupCrypto.BeginWriteAsync(output, passphrase, options.BackupKdfIterations, cancellationToken);
            var secrets = JsonSerializer.SerializeToUtf8Bytes(new Secrets(manifest, snapshotKey, string.IsNullOrEmpty(fieldKey) ? null : fieldKey), Json);
            var length = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, secrets.Length);
            await encrypted.WriteAsync(length, cancellationToken);
            await encrypted.WriteAsync(secrets, cancellationToken);
            using (var zip = new ZipArchive(encrypted, ZipArchiveMode.Create, leaveOpen: true))
            {
                // The database is already encrypted and photos are JPEGs: compressing them gains nothing.
                await AddAsync(zip, "data.db", snapshot, cancellationToken);
                foreach (var photo in photos)
                {
                    await AddAsync(zip, "photos/" + Path.GetFileName(photo), photo, cancellationToken);
                }
            }

            await encrypted.FinishAsync(cancellationToken);
            return manifest;
        }
        finally
        {
            DeleteFolder(work);
        }
    }

    public async Task<IOpenedBackup> OpenAsync(Stream input, string passphrase, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrEmpty(passphrase))
        {
            throw new BackupPassphraseException("Enter the passphrase the file was saved with.");
        }

        var work = NewWorkFolder();
        try
        {
            Secrets secrets;
            await using (var plain = await BackupCrypto.BeginReadAsync(input, passphrase, cancellationToken))
            {
                var length = new byte[4];
                if (await BackupCrypto.ReadFullyAsync(plain, length, cancellationToken) != 4)
                {
                    throw new BackupPassphraseException("The backup file is damaged.");
                }

                var size = BinaryPrimitives.ReadInt32LittleEndian(length);
                if (size is <= 0 or > 1024 * 1024)
                {
                    throw new BackupPassphraseException("The backup file is damaged.");
                }

                var json = new byte[size];
                if (await BackupCrypto.ReadFullyAsync(plain, json, cancellationToken) != size)
                {
                    throw new BackupPassphraseException("The backup file is damaged.");
                }

                secrets = JsonSerializer.Deserialize<Secrets>(json, Json) ?? throw new BackupPassphraseException("The backup file is damaged.");
                await using var zipFile = File.Create(Path.Combine(work, "content.zip"));
                await plain.CopyToAsync(zipFile, cancellationToken);
            }

            var zipPath = Path.Combine(work, "content.zip");
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var data = zip.GetEntry("data.db") ?? throw new BackupPassphraseException("The backup file has no database.");
                data.ExtractToFile(Path.Combine(work, "data.db"));
            }

            var newer = !KnownMigrations.Contains(secrets.Manifest.LastMigration) || secrets.Manifest.FormatVersion > BackupCrypto.FormatVersion;
            return new OpenedBackup(options, keyStore, work, secrets, newer);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            DeleteFolder(work);
            throw new BackupPassphraseException("The backup file is damaged.", ex);
        }
        catch
        {
            DeleteFolder(work);
            throw;
        }
    }

    /// <summary>Ids of the migrations this app version has (a file with another last migration was made by a newer app).</summary>
    internal static IReadOnlySet<string> KnownMigrations { get; } = typeof(LocalDbContext).Assembly.GetTypes()
        .Select(t => t.GetCustomAttribute<MigrationAttribute>()?.Id)
        .OfType<string>()
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>A consistent copy of the live database under a new key (SQLCipher's export, inside one read transaction).</summary>
    private async Task SnapshotAsync(string path, string hexKey, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionStrings.ConnectionString);
        await connection.OpenAsync(ct);
        await using (var attach = connection.CreateCommand())
        {
            attach.CommandText = $"ATTACH DATABASE $path AS backup KEY \"{LocalConnectionStringProvider.RawKey(hexKey)}\";";
            attach.Parameters.AddWithValue("$path", path);
            await attach.ExecuteNonQueryAsync(ct);
        }

        try
        {
            await using var export = connection.CreateCommand();
            export.CommandText = "SELECT sqlcipher_export('backup');";
            await export.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            await using var detach = connection.CreateCommand();
            detach.CommandText = "DETACH DATABASE backup;";
            await detach.ExecuteNonQueryAsync(ct);
        }
    }

    private sealed record Facts(string LastMigration, int Products, int Customers, int Sales);

    private static async Task<Facts> ReadFactsAsync(string path, string hexKey, CancellationToken ct)
    {
        await using var connection = OpenSnapshot(path, hexKey);
        await connection.OpenAsync(ct);
        await ExecAsync(connection, "PRAGMA journal_mode = DELETE;", ct);
        // The history table's first column is the migration id (its name depends on the naming convention).
        var ids = new List<string>();
        await using (var history = connection.CreateCommand())
        {
            history.CommandText = "SELECT * FROM \"__EFMigrationsHistory\";";
            await using var reader = await history.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                ids.Add(reader.GetString(0));
            }
        }

        var last = ids.Max(StringComparer.Ordinal) ?? string.Empty;
        return new Facts(last,
            Convert.ToInt32(await ScalarAsync(connection, "SELECT COUNT(*) FROM products;", ct), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToInt32(await ScalarAsync(connection, "SELECT COUNT(*) FROM customers;", ct), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToInt32(await ScalarAsync(connection, "SELECT COUNT(*) FROM sales;", ct), System.Globalization.CultureInfo.InvariantCulture));
    }

    internal static SqliteConnection OpenSnapshot(string path, string hexKey) =>
        new(new SqliteConnectionStringBuilder(LocalConnectionStringProvider.Build(path, LocalConnectionStringProvider.RawKey(hexKey)))
        {
            Pooling = false,
        }.ToString());

    internal static async Task ExecAsync(SqliteConnection connection, string sql, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    internal static async Task<object?> ScalarAsync(SqliteConnection connection, string sql, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is DBNull ? null : value;
    }

    private static async Task AddAsync(ZipArchive zip, string name, string path, CancellationToken ct)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
        await using var target = await entry.OpenAsync(ct);
        await using var source = File.OpenRead(path);
        await source.CopyToAsync(target, ct);
    }

    internal string NewWorkFolder()
    {
        var folder = Path.Combine(options.BackupWork, Guid.CreateVersion7().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    internal static void DeleteFolder(string folder)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (IOException)
        {
            // Left for the next clean-up (CleanWorkFolder at start-up); it holds only encrypted data and photos.
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above.
        }
    }

    /// <summary>Snapshot of the file's database brought to this app's schema, for reading its catalog.</summary>
    internal static LocalDbContext OpenContext(string path, string hexKey) => new(new DbContextOptionsBuilder<LocalDbContext>()
        .UseSqlite(new SqliteConnectionStringBuilder(LocalConnectionStringProvider.Build(path, LocalConnectionStringProvider.RawKey(hexKey)))
        {
            Pooling = false,
        }.ToString())
        .UseSnakeCaseNamingConvention()
        .Options);

    internal static async Task<BackupCatalog> ReadCatalogAsync(string path, string hexKey, string zipPath, CancellationToken ct)
    {
        await using var db = OpenContext(path, hexKey);
        await DatabaseInitializer.ClearLeftOverLockAsync(db, ct); // the copy may come from a counter whose update was cut off
        await db.Database.MigrateAsync(ct);
        var tenantText = await db.AppSettings.Where(s => s.Key == Application.Abstractions.Persistence.AppSettingKeys.CurrentTenantId)
            .Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (!Guid.TryParse(tenantText, out var tenantId))
        {
            return new BackupCatalog(string.Empty, new Dictionary<string, byte[]>(), []);
        }

        var products = new ProductRepository(db);
        var units = new UnitRepository(db);
        var csv = await CatalogCsvHandler.BuildCsvAsync(tenantId, products, units, new CategoryRepository(db), new BrandRepository(db),
            new TaxRepository(db), new PriceListRepository(db), new PriceRepository(db), DateTimeOffset.UtcNow, ct);

        var photos = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            foreach (var p in await products.ListAllAsync(tenantId, ct))
            {
                if (string.IsNullOrEmpty(p.ImageFile) || zip.GetEntry("photos/" + p.ImageFile) is not { } entry)
                {
                    continue;
                }

                await using var s = await entry.OpenAsync(ct);
                using var buffer = new MemoryStream();
                await s.CopyToAsync(buffer, ct);
                photos[p.Sku] = buffer.ToArray();
            }
        }

        var unitList = (await units.ListAsync(tenantId, ct)).Select(u => new BackupUnit(u.Code, u.Name, u.DecimalPlaces)).ToList();
        return new BackupCatalog(csv, photos, unitList);
    }
}

/// <summary>A decrypted backup in its own work folder.</summary>
internal sealed class OpenedBackup(
    SqliteDatabaseOptions options,
    ILocalKeyStore keyStore,
    string work,
    BackupArchive.Secrets secrets,
    bool madeByNewerApp) : IOpenedBackup
{
    public const string PendingFieldKeyName = FieldProtector.KeyName + ".pending";

    private bool _catalogRead;

    public BackupManifest Manifest => secrets.Manifest;

    public bool MadeByNewerApp => madeByNewerApp;

    private string DataPath => Path.Combine(work, "data.db");

    private string ZipPath => Path.Combine(work, "content.zip");

    public async Task StageRestoreAsync(PendingRestore restore, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(restore);
        if (_catalogRead)
        {
            throw new InvalidOperationException("Open the file again before restoring it.");
        }

        var deviceKey = await keyStore.GetAsync(LocalDatabaseKeyProvider.KeyName, cancellationToken)
                        ?? throw new InvalidOperationException("The device's database key is missing.");
        RestoreFiles.ClearStaged(options);

        // The restored database is re-keyed to this device's own key (held in its secure storage), so it opens like any other start-up.
        var temp = options.RestoreDatabasePath + ".tmp";
        File.Copy(DataPath, temp, overwrite: true);
        await using (var connection = BackupArchive.OpenSnapshot(temp, secrets.DatabaseKey))
        {
            await connection.OpenAsync(cancellationToken);
            await BackupArchive.ExecAsync(connection, "PRAGMA journal_mode = DELETE;", cancellationToken);
            await BackupArchive.ExecAsync(connection, $"PRAGMA rekey = \"{LocalConnectionStringProvider.RawKey(deviceKey)}\";", cancellationToken);
        }

        SqliteConnection.ClearAllPools();
        File.Move(temp, options.RestoreDatabasePath, overwrite: true);

        Directory.CreateDirectory(options.RestorePhotosDirectory);
        using (var zip = ZipFile.OpenRead(ZipPath))
        {
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("photos/", StringComparison.Ordinal) && e.Name.Length > 0))
            {
                if (entry.Name.IndexOfAny(['/', '\\']) >= 0 || entry.Name.Contains("..", StringComparison.Ordinal))
                {
                    continue;
                }

                entry.ExtractToFile(Path.Combine(options.RestorePhotosDirectory, entry.Name), overwrite: true);
            }
        }

        await keyStore.SetAsync(PendingFieldKeyName, secrets.FieldKey ?? string.Empty, cancellationToken);
        await RestoreFiles.WriteJsonAtomicallyAsync(options.RestoreMarkerPath, restore, cancellationToken);
    }

    public async Task<BackupCatalog> ReadCatalogAsync(CancellationToken cancellationToken = default)
    {
        // Reading migrates the work copy to this app's schema; it is never staged afterwards.
        _catalogRead = true;
        return await BackupArchive.ReadCatalogAsync(DataPath, secrets.DatabaseKey, ZipPath, cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        BackupArchive.DeleteFolder(work);
        return ValueTask.CompletedTask;
    }
}
