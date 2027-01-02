using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Abstractions.Devices;

/// <summary>Server side: persistence for enrolment and device tokens (PostgreSQL).</summary>
public interface ICloudDeviceStore
{
    /// <summary>Runs <paramref name="work"/> in one database transaction and saves all staged changes.</summary>
    Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default);

    /// <summary>The account a device is enrolled in, asked before the account is known (enrolment and token refresh). Null if unknown.</summary>
    Task<Guid?> TenantOfDeviceAsync(Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>Whether any account already uses this business id or business code. Says nothing else about that account.</summary>
    Task<BusinessClash> FindBusinessClashAsync(Guid tenantId, string code, CancellationToken cancellationToken = default);

    /// <summary>Before the account is known, only the code presented in <see cref="ITenantScope.PresentCode"/> can be found.</summary>
    Task<ActivationCode?> FindActivationCodeAsync(string codeHash, CancellationToken cancellationToken = default);

    void Add(ActivationCode code);

    Task<Tenant?> GetTenantAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Tenant?> GetTenantByCodeAsync(string code, CancellationToken cancellationToken = default);

    Task<BusinessProfile?> GetProfileAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<Branch?> GetBranchAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Branch?> GetBranchByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken = default);

    Task<Device?> GetDeviceAsync(Guid id, CancellationToken cancellationToken = default);

    void Add(Tenant tenant);

    void Add(BusinessProfile profile);

    void Add(Branch branch);

    void Add(Device device);

    Task<DeviceCredential?> GetCredentialAsync(Guid deviceId, CancellationToken cancellationToken = default);

    void Add(DeviceCredential credential);

    Task<DeviceRefreshToken?> FindRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken = default);

    void Add(DeviceRefreshToken token);

    /// <summary>Revokes every unrevoked token of the family, or of the device when <paramref name="familyId"/> is null.</summary>
    Task RevokeRefreshTokensAsync(Guid deviceId, Guid? familyId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>True when a token issued after this one was already used: the device got its answer, so this one is an old copy.</summary>
    Task<bool> WasFamilyUsedAfterAsync(DeviceRefreshToken token, CancellationToken cancellationToken = default);

    /// <summary>Revokes the family's tokens that were issued but never used.</summary>
    Task RevokeUnusedTokensAsync(Guid familyId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>True while the device holds a sign-in that still works.</summary>
    Task<bool> HasLiveRefreshTokenAsync(Guid deviceId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>True when another counter took over this device's receipt numbers (Sprint 10 Step 3c).</summary>
    Task<bool> IsContinuedByAnotherCounterAsync(Guid deviceId, CancellationToken cancellationToken = default);

    Task<DeviceNonce?> FindNonceAsync(Guid deviceId, string nonceHash, CancellationToken cancellationToken = default);

    void Add(DeviceNonce nonce);

    /// <summary>Removes this device's spent and expired challenge rows so the table can't grow without bound.</summary>
    Task PruneNoncesAsync(Guid deviceId, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DeviceListItem>> ListDevicesAsync(CancellationToken cancellationToken = default);
}

public enum BusinessClash
{
    None,
    SameBusiness,
    CodeInUse,
}

public sealed record DeviceListItem(Guid DeviceId, string DeviceName, string TenantCode, string BranchCode, string Platform,
    string? CredentialStatus, DateTimeOffset? EnrolledAt, DateTimeOffset? RevokedAt);

/// <summary>Issues short-lived device access tokens (JWT, ES256) in the Cloud API.</summary>
public interface IAccessTokenIssuer
{
    (string Token, DateTimeOffset ExpiresAt) Issue(Guid deviceId, Guid tenantId, Guid branchId);
}

/// <summary>Verifies ECDSA P-256 / SHA-256 signatures (DER) made by device keys.</summary>
public interface IDeviceSignatureVerifier
{
    /// <summary>False if the key is not a valid P-256 SubjectPublicKeyInfo.</summary>
    bool IsSupportedPublicKey(string publicKeySpkiBase64);

    bool Verify(string publicKeySpkiBase64, byte[] data, string signatureBase64);
}
