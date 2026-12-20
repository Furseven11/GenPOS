using System.Security.Cryptography;

namespace UniversalPOS.Infrastructure.Sqlite.Security;

/// <summary>
/// Provides the per-device 256-bit SQLCipher key. Generated randomly on first run and kept only in
/// <see cref="ILocalKeyStore"/>; never derived from anything in the app package.
/// </summary>
public sealed class LocalDatabaseKeyProvider(ILocalKeyStore keyStore)
{
    public const string KeyName = "universalpos.db.key.v1";

    /// <param name="databaseExists">
    /// If the database file already exists, a missing key is an error: generating a new key would make the
    /// existing data unreadable, so we refuse instead of silently starting over.
    /// </param>
    public async Task<string> GetOrCreateAsync(bool databaseExists, CancellationToken cancellationToken = default)
    {
        var existing = await keyStore.GetAsync(KeyName, cancellationToken);
        if (!string.IsNullOrEmpty(existing))
        {
            return existing;
        }

        if (databaseExists)
        {
            throw new LocalDatabaseKeyMissingException(
                "The local database exists but its encryption key is missing from secure storage. " +
                "The database was NOT modified. Restore the key or the device backup before continuing.");
        }

        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await keyStore.SetAsync(KeyName, key, cancellationToken);
        return key;
    }
}

public sealed class LocalDatabaseKeyMissingException : Exception
{
    public LocalDatabaseKeyMissingException(string message) : base(message) { }

    public LocalDatabaseKeyMissingException(string message, Exception innerException) : base(message, innerException) { }

    public LocalDatabaseKeyMissingException() { }
}
