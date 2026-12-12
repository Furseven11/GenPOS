using System.Globalization;
using UniversalPOS.Application.Abstractions.Devices;

namespace UniversalPOS.App.Services;

/// <summary>
/// The device's cloud refresh token in MAUI SecureStorage (Android Keystore-backed / DPAPI). Never in SQLite,
/// never logged. Stored as separate entries so no reflection-based JSON is needed in trimmed builds.
/// </summary>
public sealed class SecureStorageDeviceCredentialVault : IDeviceCredentialVault
{
    private const string DeviceIdKey = "upos.cloud.device_id";
    private const string RefreshTokenKey = "upos.cloud.refresh_token";
    private const string ExpiresAtKey = "upos.cloud.refresh_expires_at";

    public async Task<StoredDeviceCredential?> GetAsync(CancellationToken cancellationToken = default)
    {
        var deviceId = await SecureStorage.Default.GetAsync(DeviceIdKey);
        var token = await SecureStorage.Default.GetAsync(RefreshTokenKey);
        var expires = await SecureStorage.Default.GetAsync(ExpiresAtKey);
        if (!Guid.TryParse(deviceId, out var id) || string.IsNullOrEmpty(token)
            || !DateTimeOffset.TryParse(expires, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var expiresAt))
        {
            return null;
        }

        return new StoredDeviceCredential(id, token, expiresAt);
    }

    public async Task SaveAsync(StoredDeviceCredential credential, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        await SecureStorage.Default.SetAsync(DeviceIdKey, credential.DeviceId.ToString());
        await SecureStorage.Default.SetAsync(RefreshTokenKey, credential.RefreshToken);
        await SecureStorage.Default.SetAsync(ExpiresAtKey, credential.RefreshTokenExpiresAt.ToString("O", CultureInfo.InvariantCulture));
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        SecureStorage.Default.Remove(DeviceIdKey);
        SecureStorage.Default.Remove(RefreshTokenKey);
        SecureStorage.Default.Remove(ExpiresAtKey);
        return Task.CompletedTask;
    }
}
