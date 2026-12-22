using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Purchasing;

public enum SupplierStatus
{
    Active = 1,

    /// <summary>Hidden from pickers; kept because it has history.</summary>
    Inactive = 2,
}

/// <summary>
/// Someone the store buys from. Master data shared by the account's stores; what each store owes is per store
/// (<see cref="SupplierAccount"/>). The TIN is kept encrypted (field-level AES-GCM, set by the application layer).
/// </summary>
public sealed class Supplier : AuditableEntity, ITenantOwned
{
    public const int MaxTermsDays = 365;

    public Supplier(Guid id, Guid tenantId, string code, string name, string? contactPerson, string? phone, string? address,
        string? tinProtected, int? termsDays, string? notes, DateTimeOffset createdAt, Guid? createdBy)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        Code = Guard.Code(code, "Supplier code");
        SetDetailsCore(name, contactPerson, phone, address, tinProtected, termsDays, notes);
        Status = SupplierStatus.Active;
    }

    private Supplier() { }

    public Guid TenantId { get; private set; }

    /// <summary>Short code such as <c>S0001</c>, unique in the business.</summary>
    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public string? ContactPerson { get; private set; }

    public string? Phone { get; private set; }

    public string? Address { get; private set; }

    /// <summary>The supplier's TIN, encrypted; null when not given.</summary>
    public string? TinProtected { get; private set; }

    /// <summary>Days the store has to pay a delivery on terms; null = pay on delivery.</summary>
    public int? TermsDays { get; private set; }

    public string? Notes { get; private set; }

    public SupplierStatus Status { get; private set; }

    public bool IsActive => Status == SupplierStatus.Active;

    public void SetDetails(string name, string? contactPerson, string? phone, string? address, string? tinProtected, int? termsDays, string? notes,
        DateTimeOffset now)
    {
        SetDetailsCore(name, contactPerson, phone, address, tinProtected, termsDays, notes);
        Touch(now);
    }

    /// <summary>
    /// Takes the cloud's copy (Sprint 10 download). The code never changes, and the TIN stays as it is on this device:
    /// it is encrypted with this device's own key, so another device's copy can't be read here.
    /// </summary>
    public void ApplyRemote(string name, string? contactPerson, string? phone, string? address, int? termsDays, string? notes,
        SupplierStatus status, long rowVersion, DateTimeOffset updatedAt)
    {
        if (!Enum.IsDefined(status))
        {
            throw new DomainException("Unknown supplier status.");
        }

        SetDetailsCore(name, contactPerson, phone, address, TinProtected, termsDays, notes);
        Status = status;
        AdoptRemoteVersion(rowVersion, updatedAt);
    }

    public void SetStatus(SupplierStatus status, DateTimeOffset now)
    {
        if (!Enum.IsDefined(status))
        {
            throw new DomainException("Unknown supplier status.");
        }

        Status = status;
        Touch(now);
    }

    private void SetDetailsCore(string name, string? contactPerson, string? phone, string? address, string? tinProtected, int? termsDays,
        string? notes)
    {
        Name = Guard.Required(name, "Supplier name", 100);
        ContactPerson = Guard.Optional(contactPerson, "Contact person", 100);
        Phone = Guard.Optional(phone, "Phone", 30);
        Address = Guard.Optional(address, "Address", 200);
        TinProtected = Guard.Optional(tinProtected, "TIN", 400);
        if (termsDays is < 1 or > MaxTermsDays)
        {
            throw new DomainException($"Terms are 1 to {MaxTermsDays} days, or empty to pay on delivery.");
        }

        TermsDays = termsDays;
        Notes = Guard.Optional(notes, "Notes", 300);
    }
}
