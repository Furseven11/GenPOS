using Microsoft.Data.Sqlite;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence;

public sealed class SqliteDatabaseOptions
{
    /// <summary>Full path of the database file (on the device: <c>FileSystem.AppDataDirectory</c>).</summary>
    public required string DatabasePath { get; init; }

    /// <summary>How many pre-migration backups to keep next to the database.</summary>
    public int BackupsToKeep { get; init; } = 5;
}

/// <summary>
/// Holds the keyed connection string once <see cref="DatabaseInitializer"/> has loaded the key.
/// Using the database before initialization is a programming error and throws.
/// </summary>
public sealed class LocalConnectionStringProvider
{
    private string? _connectionString;

    public string ConnectionString =>
        _connectionString ?? throw new InvalidOperationException("Local database is not initialized. Call DatabaseInitializer.InitializeAsync first.");

    public bool IsInitialized => _connectionString is not null;

    internal void Set(string databasePath, string hexKey)
    {
        _connectionString = Build(databasePath, RawKey(hexKey));
    }

    /// <summary>
    /// SQLCipher raw-key form <c>x'64 hex chars'</c>: the random 256-bit key is used directly, skipping the
    /// passphrase KDF (which would cost ~0.5 s per connection on a low-end POS terminal).
    /// </summary>
    public static string RawKey(string hexKey)
    {
        if (hexKey.Length != 64 || !hexKey.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("Database key must be 64 hex characters.", nameof(hexKey));
        }

        return $"x'{hexKey}'";
    }

    public static string Build(string databasePath, string? hexKey) => new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Cache = SqliteCacheMode.Private,
        ForeignKeys = true,
        Pooling = true,
        Password = hexKey,
    }.ToString();
}
