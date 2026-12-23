using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Gadgets;

public enum QuotationStatus
{
    Open = 1,
    Sold = 2,
    Cancelled = 3,
}

/// <summary>
/// A quotation, usually a PC build with its parts by slot, or a ready-made package (docs/SPRINT-14.md §3). It is a price
/// list for one customer, not a sale: no stock and no money moves. It can be changed until sold; the newest version wins.
/// A package has no customer and no end date and is seen by every store.
/// </summary>
public sealed class Quotation : AuditableEntity, ITenantOwned
{
    public Quotation(Guid id, Guid tenantId, Guid branchId, Guid deviceId, string number, bool isPackage, DateTimeOffset createdAt, Guid createdBy)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        Number = Guard.Required(number, "Number", 40);
        IsPackage = isPackage;
        Status = QuotationStatus.Open;
    }

    private Quotation() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public string Number { get; private set; } = null!;

    public bool IsPackage { get; private set; }

    /// <summary>"Gaming PC, Ryzen 5" — what the customer and the staff call it.</summary>
    public string Title { get; private set; } = null!;

    public QuotationStatus Status { get; private set; }

    public Guid? CustomerId { get; private set; }

    public string? CustomerName { get; private set; }

    public string? Phone { get; private set; }

    /// <summary>Last day the prices hold; null for a package.</summary>
    public DateOnly? ValidUntil { get; private set; }

    public string? Notes { get; private set; }

    public string? PreparedBy { get; private set; }

    public Guid? SaleId { get; private set; }

    public string? SaleNumber { get; private set; }

    public IReadOnlyList<AgreedLine> Lines { get; private set; } = [];

    public decimal Total => AgreedLine.Total(Lines);

    /// <summary>The quoted prices still hold. A package always sells at its own prices.</summary>
    public bool PricesHoldOn(DateOnly today) => Status == QuotationStatus.Open && (IsPackage || ValidUntil is not { } until || today <= until);

    public void Edit(string? title, Guid? customerId, string? customerName, string? phone, DateOnly? validUntil, string? notes, string? preparedBy,
        IEnumerable<AgreedLine> lines, DateTimeOffset now)
    {
        if (Status != QuotationStatus.Open)
        {
            throw new DomainException("This quotation is closed. Make a copy instead.");
        }

        var checkedLines = AgreedLine.Check(lines, required: true);
        Title = Guard.Required(title, IsPackage ? "Package name" : "Title", 100);
        CustomerId = IsPackage || customerId == Guid.Empty ? null : customerId;
        CustomerName = IsPackage ? null : Guard.Optional(customerName, "Customer name", 100);
        Phone = IsPackage ? null : Guard.Optional(phone, "Phone", 30);
        ValidUntil = IsPackage ? null : validUntil ?? throw new DomainException("Choose until when the prices hold.");
        Notes = Guard.Optional(notes, "Notes", 500);
        PreparedBy = Guard.Optional(preparedBy, "Prepared by", 100);
        Lines = checkedLines;
        Touch(now);
    }

    public void Cancel(DateTimeOffset now)
    {
        if (Status == QuotationStatus.Sold)
        {
            throw new DomainException("This quotation was sold.");
        }

        Status = QuotationStatus.Cancelled;
        Touch(now);
    }

    /// <summary>A sale was made from it. A package stays open for the next customer.</summary>
    public void MarkSold(Guid saleId, string saleNumber, DateTimeOffset now)
    {
        if (IsPackage)
        {
            return;
        }

        if (Status != QuotationStatus.Open)
        {
            throw new DomainException("This quotation is already closed.");
        }

        SaleId = Guard.NotEmpty(saleId, nameof(saleId));
        SaleNumber = Guard.Required(saleNumber, "Sale number", 40);
        Status = QuotationStatus.Sold;
        Touch(now);
    }

    /// <summary>Its sale was voided: the customer can still buy it.</summary>
    public void Reopen(DateTimeOffset now)
    {
        SaleId = null;
        SaleNumber = null;
        Status = QuotationStatus.Open;
        Touch(now);
    }

    /// <summary>Another device's newer version of the same quotation.</summary>
    public void ApplyRemote(QuotationStatus status, string title, Guid? customerId, string? customerName, string? phone, DateOnly? validUntil, string? notes,
        string? preparedBy, Guid? saleId, string? saleNumber, IEnumerable<AgreedLine> lines, long rowVersion, DateTimeOffset updatedAt)
    {
        Lines = AgreedLine.Check(lines, required: true);
        Status = Enum.IsDefined(status) ? status : throw new DomainException("Unknown quotation status.");
        Title = Guard.Required(title, "Title", 100);
        CustomerId = customerId;
        CustomerName = Guard.Optional(customerName, "Customer name", 100);
        Phone = Guard.Optional(phone, "Phone", 30);
        ValidUntil = validUntil;
        Notes = Guard.Optional(notes, "Notes", 500);
        PreparedBy = Guard.Optional(preparedBy, "Prepared by", 100);
        SaleId = saleId;
        SaleNumber = Guard.Optional(saleNumber, "Sale number", 40);
        AdoptRemoteVersion(rowVersion, updatedAt);
    }
}
