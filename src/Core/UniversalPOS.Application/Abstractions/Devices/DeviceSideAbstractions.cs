using UniversalPOS.Contracts.Devices;

namespace UniversalPOS.Application.Abstractions.Devices;

/// <summary>
/// The device's enrolment key pair (ECDSA P-256). The private key never leaves the platform key store
/// (Android Keystore, Windows CNG). Signatures are DER-encoded ECDSA over SHA-256.
/// </summary>
public interface IDeviceKeyStore
{
    /// <summary>Creates a new key pair, replacing any old one. Returns the public key as base64 SubjectPublicKeyInfo.</summary>
    Task<string> CreateKeyAsync(CancellationToken cancellationToken = default);

    Task<string?> GetPublicKeyAsync(CancellationToken cancellationToken = default);

    Task<byte[]> SignAsync(byte[] data, CancellationToken cancellationToken = default);
}

/// <summary>Where the device keeps its cloud credential (MAUI SecureStorage). Never SQLite, never logs.</summary>
public interface IDeviceCredentialVault
{
    Task<StoredDeviceCredential?> GetAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(StoredDeviceCredential credential, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}

public sealed record StoredDeviceCredential(Guid DeviceId, string RefreshToken, DateTimeOffset RefreshTokenExpiresAt);

/// <summary>Device side: the Cloud API's device endpoints. Failures throw <see cref="Devices.CloudRequestException"/>.</summary>
public interface ICloudDeviceApi
{
    Task<EnrolDeviceResponse> EnrolAsync(EnrolDeviceRequest request, CancellationToken cancellationToken = default);

    Task<TokenNonceResponse> GetNonceAsync(Guid deviceId, CancellationToken cancellationToken = default);

    Task<TokenResponse> RefreshAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default);

    Task<DeviceStatusResponse> GetStatusAsync(string accessToken, CancellationToken cancellationToken = default);
}
