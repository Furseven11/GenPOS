using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Devices;

public enum ActivationCodeKind
{
    LinkBusiness = 1,
    JoinBranch = 2,
}

/// <summary>
/// Server side: a one-time code that lets a device enrol. Only the SHA-256 hash of the code is stored.
/// </summary>
public sealed class ActivationCode : Entity
{
    public ActivationCode(Guid id, string codeHash, ActivationCodeKind kind, Guid? tenantId, Guid? branchId,
        DateTimeOffset createdAt, DateTimeOffset expiresAt, string? note, Guid? accountId = null)
        : base(id)
    {
        CodeHash = Guard.Required(codeHash, nameof(codeHash), 128);
        Kind = Enum.IsDefined(kind) ? kind : throw new DomainException("Unknown activation code kind.");
        if (kind == ActivationCodeKind.JoinBranch && (tenantId is null || branchId is null))
        {
            throw new DomainException("A join-branch code needs a business and a branch.");
        }

        if (kind == ActivationCodeKind.LinkBusiness && (tenantId is not null || branchId is not null))
        {
            throw new DomainException("A link-business code creates a new business; it can't name one.");
        }

        TenantId = tenantId;
        BranchId = branchId;
        AccountId = accountId;
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
        ExpiresAt = expiresAt > createdAt ? Guard.Utc(expiresAt, nameof(expiresAt)) : throw new DomainException("Expiry must be in the future.");
        Note = Guard.Optional(note, nameof(note), 200);
    }

    private ActivationCode() { }

    public string CodeHash { get; private set; } = null!;

    public ActivationCodeKind Kind { get; private set; }

    public Guid? TenantId { get; private set; }

    public Guid? BranchId { get; private set; }

    /// <summary>The account (plan) a link-business code starts (Sprint 11).</summary>
    public Guid? AccountId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? UsedAt { get; private set; }

    public Guid? UsedByDeviceId { get; private set; }

    public string? Note { get; private set; }

    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAt;

    public void MarkUsed(Guid deviceId, DateTimeOffset now)
    {
        if (UsedAt is not null)
        {
            throw new DomainException("This activation code was already used.");
        }

        if (IsExpired(now))
        {
            throw new DomainException("This activation code has expired.");
        }

        UsedAt = Guard.Utc(now, nameof(now));
        UsedByDeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
    }
}

public enum DeviceCredentialStatus
{
    Active = 1,
    Revoked = 2,
}

/// <summary>Server side: the public key an enrolled device signs with, and whether the device is still allowed.</summary>
public sealed class DeviceCredential : Entity, IBranchOwned
{
    public DeviceCredential(Guid id, Guid deviceId, Guid tenantId, Guid branchId, string publicKeySpki, string algorithm,
        DateTimeOffset enrolledAt)
        : base(id)
    {
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        PublicKeySpki = Guard.Required(publicKeySpki, nameof(publicKeySpki), 512);
        Algorithm = Guard.Required(algorithm, nameof(algorithm), 16);
        EnrolledAt = Guard.Utc(enrolledAt, nameof(enrolledAt));
        Status = DeviceCredentialStatus.Active;
    }

    private DeviceCredential() { }

    public Guid DeviceId { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public string PublicKeySpki { get; private set; } = null!;

    public string Algorithm { get; private set; } = null!;

    public DeviceCredentialStatus Status { get; private set; }

    public DateTimeOffset EnrolledAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public string? RevokedReason { get; private set; }

    public bool IsActive => Status == DeviceCredentialStatus.Active;

    public void Revoke(string reason, DateTimeOffset now)
    {
        if (!IsActive)
        {
            return;
        }

        Status = DeviceCredentialStatus.Revoked;
        RevokedAt = Guard.Utc(now, nameof(now));
        RevokedReason = Guard.Required(reason, nameof(reason), 200);
    }

    /// <summary>Re-enrolment of a revoked device with a new code and a new key.</summary>
    public void Reactivate(string publicKeySpki, Guid branchId, DateTimeOffset now)
    {
        if (IsActive)
        {
            throw new DomainException("This device is already enrolled.");
        }

        PublicKeySpki = Guard.Required(publicKeySpki, nameof(publicKeySpki), 512);
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        EnrolledAt = Guard.Utc(now, nameof(now));
        Status = DeviceCredentialStatus.Active;
        RevokedAt = null;
        RevokedReason = null;
    }
}

/// <summary>Server side: one refresh token (hash only). Rotated on every use; reuse revokes the family.</summary>
public sealed class DeviceRefreshToken : Entity
{
    public DeviceRefreshToken(Guid id, Guid deviceId, Guid familyId, string tokenHash, DateTimeOffset issuedAt, DateTimeOffset expiresAt)
        : base(id)
    {
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        FamilyId = Guard.NotEmpty(familyId, nameof(familyId));
        TokenHash = Guard.Required(tokenHash, nameof(tokenHash), 128);
        IssuedAt = Guard.Utc(issuedAt, nameof(issuedAt));
        ExpiresAt = Guard.Utc(expiresAt, nameof(expiresAt));
    }

    private DeviceRefreshToken() { }

    public Guid DeviceId { get; private set; }

    public Guid FamilyId { get; private set; }

    public string TokenHash { get; private set; } = null!;

    public DateTimeOffset IssuedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? UsedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>Already rotated or revoked: presenting it again means it was copied.</summary>
    public bool IsSpent => UsedAt is not null || RevokedAt is not null;

    public void MarkUsed(DateTimeOffset now) => UsedAt ??= Guard.Utc(now, nameof(now));

    public void Revoke(DateTimeOffset now) => RevokedAt ??= Guard.Utc(now, nameof(now));
}

/// <summary>Server side: a single-use challenge the device signs to prove it holds its private key.</summary>
public sealed class DeviceNonce : Entity
{
    public DeviceNonce(Guid id, Guid deviceId, string nonceHash, DateTimeOffset expiresAt)
        : base(id)
    {
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        NonceHash = Guard.Required(nonceHash, nameof(nonceHash), 128);
        ExpiresAt = Guard.Utc(expiresAt, nameof(expiresAt));
    }

    private DeviceNonce() { }

    public Guid DeviceId { get; private set; }

    public string NonceHash { get; private set; } = null!;

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? UsedAt { get; private set; }

    public bool TryUse(DateTimeOffset now)
    {
        if (UsedAt is not null || now >= ExpiresAt)
        {
            return false;
        }

        UsedAt = Guard.Utc(now, nameof(now));
        return true;
    }
}
