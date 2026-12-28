using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Organization;

public enum BranchStatus
{
    Active = 1,
    Inactive = 2,
}

/// <summary>A store of a tenant. Belongs to exactly one tenant for its whole life.</summary>
public sealed class Branch : AuditableEntity, ITenantOwned
{
    public Branch(
        Guid id,
        Guid tenantId,
        string code,
        string name,
        string? address,
        DateTimeOffset createdAt,
        string timeZone = BusinessProfile.DefaultTimeZone,
        Guid? createdBy = null)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        Code = Guard.Code(code, "Branch code");
        Name = Guard.Required(name, "Branch name", 200);
        Address = Guard.Optional(address, nameof(address), 500);
        TimeZone = Guard.Required(timeZone, nameof(timeZone), 64);
        Status = BranchStatus.Active;
    }

    private Branch() { }

    /// <summary>Immutable: a branch never moves to another tenant.</summary>
    public Guid TenantId { get; private set; }

    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public string? Address { get; private set; }

    public string TimeZone { get; private set; } = BusinessProfile.DefaultTimeZone;

    public BranchStatus Status { get; private set; }

    public void Rename(string name, DateTimeOffset now)
    {
        Name = Guard.Required(name, "Branch name", 200);
        Touch(now);
    }

    public void Update(string name, string? address, DateTimeOffset now)
    {
        Name = Guard.Required(name, "Branch name", 200);
        Address = Guard.Optional(address, nameof(address), 500);
        Touch(now);
    }

    /// <summary>Takes the cloud's copy (Sprint 10 download). Code and time zone never change.</summary>
    public void ApplyRemote(string name, string? address, BranchStatus status, long rowVersion, DateTimeOffset updatedAt)
    {
        if (!Enum.IsDefined(status))
        {
            throw new DomainException("Unknown branch status.");
        }

        Name = Guard.Required(name, "Branch name", 200);
        Address = Guard.Optional(address, nameof(address), 500);
        Status = status;
        AdoptRemoteVersion(rowVersion, updatedAt);
    }

    public void Deactivate(DateTimeOffset now)
    {
        Status = BranchStatus.Inactive;
        Touch(now);
    }
}
