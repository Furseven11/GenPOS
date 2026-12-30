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

    /// <summary>Which branch a device code is for and, with <c>Leave</c>, gives up this device's place in its present branch.</summary>
    Task<MoveDeviceResponse> MoveAsync(string accessToken, MoveDeviceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Which business and branch a counter code is for. Works for a device of any account, or of none.</summary>
    Task<CheckDeviceCodeResponse> CheckCodeAsync(CheckDeviceCodeRequest request, CancellationToken cancellationToken = default);

    /// <summary>Ends this device's place in its account.</summary>
    Task LeaveAsync(string accessToken, LeaveDeviceRequest request, CancellationToken cancellationToken = default);

    /// <summary>The plan of this device's business, signed (Sprint 11).</summary>
    Task<SignedLicence> GetLicenceAsync(string accessToken, CancellationToken cancellationToken = default);

    /// <summary>What went wrong inside the app since the last report (Sprint 18).</summary>
    Task ReportProblemsAsync(string accessToken, ReportAppProblemsRequest request, CancellationToken cancellationToken = default);
}

/// <summary>This machine's own id as a SHA-256, so the server can tell a device that already had a free trial. Null if there is none.</summary>
public interface IHardwareIdentity
{
    string? Hash { get; }
}

/// <summary>Until the host registers the platform's own one: a trial can't be started without it, everything else works.</summary>
public sealed class NoHardwareIdentity : IHardwareIdentity
{
    public string? Hash => null;
}
