using UniversalPOS.Infrastructure.Sqlite.Security;

namespace UniversalPOS.App.Services;

/// <summary>
/// Device secrets in MAUI SecureStorage: Android Keystore-backed EncryptedSharedPreferences on Android,
/// DPAPI on Windows. Excluded from OS backups (allowBackup=false + data extraction rules).
/// </summary>
public sealed class SecureStorageKeyStore : ILocalKeyStore
{
    public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) =>
        SecureStorage.Default.GetAsync(name);

    public Task SetAsync(string name, string value, CancellationToken cancellationToken = default) =>
        SecureStorage.Default.SetAsync(name, value);
}
