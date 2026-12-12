using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Organization;

public enum TenantStatus
{
    Active = 1,
    Suspended = 2,
    Closed = 3,
}

/// <summary>A business account. Owns stores (branches), devices and shared master data.</summary>
public sealed class Tenant : AuditableEntity
{
    public const int NameMaxLength = 200;

    public Tenant(Guid id, string code, string name, DateTimeOffset createdAt, Guid? createdBy = null)
        : base(id, createdAt, createdBy)
    {
        Code = Guard.Code(code, "Business code");
        Name = Guard.Required(name, "Business name", NameMaxLength);
        Status = TenantStatus.Active;
    }

    private Tenant() { }

    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public TenantStatus Status { get; private set; }

    /// <summary>True once the offline-created business has been linked to a cloud account.</summary>
    public bool IsLinkedToCloud { get; private set; }

    public void Rename(string name, DateTimeOffset now)
    {
        Name = Guard.Required(name, "Business name", NameMaxLength);
        Touch(now);
    }

    public void MarkLinkedToCloud(DateTimeOffset now)
    {
        IsLinkedToCloud = true;
        Touch(now);
    }
}
