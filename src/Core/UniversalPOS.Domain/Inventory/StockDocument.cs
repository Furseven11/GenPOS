using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Inventory;

public enum StockDocumentType
{
    Opening = 1,
    Delivery = 2,
    Adjustment = 3,
    Conversion = 4,
    Count = 5,

    /// <summary>From one service of the branch to another, e.g. soft drinks from the store to the carinderia (docs/SPRINT-39.md).</summary>
    ServiceTransfer = 6,
}

public enum StockDocumentStatus
{
    Draft = 1,
    Posted = 2,

    /// <summary>Posted, then cancelled by a reversal document (which points back with ReversalOfId).</summary>
    Reversed = 3,
}

public enum StockLineDirection
{
    In = 1,
    Out = 2,
}

/// <summary>
/// A stock document (opening stock, delivery, adjustment, open sack / repack, count). Drafts can be changed or
/// deleted and stay on the device; posting writes the stock movements and makes the document read-only.
/// </summary>
public sealed class StockDocument : Entity, ITenantOwned
{
    public const int MaxLines = 2_000;
    public const int MaxCountLines = 50_000;

    private readonly List<StockDocumentLine> _lines = [];

    public StockDocument(Guid id, Guid tenantId, Guid branchId, Guid deviceId, StockDocumentType type, DateTimeOffset createdAt,
        Guid createdBy)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        if (!Enum.IsDefined(type))
        {
            throw new DomainException("Unknown document type.");
        }

        Type = type;
        Status = StockDocumentStatus.Draft;
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
        CreatedBy = Guard.NotEmpty(createdBy, nameof(createdBy));
        UpdatedAt = CreatedAt;
    }

    private StockDocument() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public StockDocumentType Type { get; private set; }

    public StockDocumentStatus Status { get; private set; }

    /// <summary>The service whose stock it changes (docs/SPRINT-39.md); null = each item's own service.</summary>
    public BusinessArea? Area { get; private set; }

    /// <summary>Transfer to another service: where the goods go.</summary>
    public BusinessArea? ToArea { get; private set; }

    /// <summary>Per-device number given when posted (e.g. DLV-1A2B3C4D-000012).</summary>
    public string? Number { get; private set; }

    /// <summary>Delivery: who delivered, as text (the supplier's name when picked from the list; free text before Sprint 08).</summary>
    public string? Supplier { get; private set; }

    /// <summary>Delivery: the supplier picked from the list (Sprint 08); null for free-text and older deliveries.</summary>
    public Guid? SupplierId { get; private set; }

    /// <summary>Delivery: the purchase order it receives, if any.</summary>
    public Guid? PurchaseOrderId { get; private set; }

    /// <summary>Delivery receipt or supplier invoice number.</summary>
    public string? Reference { get; private set; }

    public AdjustmentReason? Reason { get; private set; }

    public string? Notes { get; private set; }

    /// <summary>Count: hide expected quantities from the person counting.</summary>
    public bool BlindCount { get; private set; }

    /// <summary>Count: limited to one category (null = whole store).</summary>
    public Guid? CategoryId { get; private set; }

    public Guid? ReversalOfId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? PostedAt { get; private set; }

    public Guid? PostedBy { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    public long RowVersion { get; private set; } = 1;

    public IReadOnlyList<StockDocumentLine> Lines => _lines;

    public bool IsDraft => Status == StockDocumentStatus.Draft;

    public void SetHeader(string? supplier, string? reference, AdjustmentReason? reason, string? notes, DateTimeOffset now)
    {
        RequireDraft();
        if (reason is { } r && !Enum.IsDefined(r))
        {
            throw new DomainException("Unknown reason.");
        }

        Supplier = Guard.Optional(supplier, "Supplier", 100);
        Reference = Guard.Optional(reference, "Reference", 50);
        Reason = reason;
        Notes = Guard.Optional(notes, "Notes", 300);
        Touch(now);
    }

    /// <summary>The service this document is for.</summary>
    public void SetService(BusinessArea? area, BusinessArea? to, DateTimeOffset now)
    {
        RequireDraft();
        if ((area is { } a && !ServiceRules.IsOne(a)) || (to is { } t && !ServiceRules.IsOne(t)))
        {
            throw new DomainException("Choose one service.");
        }

        if (to is not null != (Type == StockDocumentType.ServiceTransfer) || (to is not null && (area is null || area == to)))
        {
            throw new DomainException("Choose which service the goods go to.");
        }

        (Area, ToArea) = (area, to);
        Touch(now);
    }

    /// <summary>Links a delivery to a listed supplier and, optionally, the purchase order it receives.</summary>
    public void SetSupplier(Guid? supplierId, Guid? purchaseOrderId, DateTimeOffset now)
    {
        RequireDraft();
        if ((supplierId is not null || purchaseOrderId is not null) && Type != StockDocumentType.Delivery)
        {
            throw new DomainException("Only deliveries have a supplier.");
        }

        if (purchaseOrderId is not null && supplierId is null)
        {
            throw new DomainException("A delivery for a purchase order needs its supplier.");
        }

        SupplierId = supplierId;
        PurchaseOrderId = purchaseOrderId;
        Touch(now);
    }

    public void SetCountScope(Guid? categoryId, bool blind, DateTimeOffset now)
    {
        RequireDraft();
        if (Type != StockDocumentType.Count)
        {
            throw new DomainException("Only counts have a count scope.");
        }

        CategoryId = categoryId == Guid.Empty ? null : categoryId;
        BlindCount = blind;
        Touch(now);
    }

    /// <summary>Replaces all lines of the draft.</summary>
    public void ReplaceLines(IEnumerable<StockDocumentLine> lines, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        RequireDraft();
        var list = lines.ToList();
        if (list.Count > (Type == StockDocumentType.Count ? MaxCountLines : MaxLines))
        {
            throw new DomainException("The document has too many lines.");
        }

        for (var i = 0; i < list.Count; i++)
        {
            list[i].LineNumber = i + 1;
        }

        _lines.Clear();
        _lines.AddRange(list);
        Touch(now);
    }

    /// <summary>Count: records the counted quantity (base units) of one line; null clears it.</summary>
    public void SetCounted(Guid productId, Quantity? counted, DateTimeOffset now)
    {
        RequireDraft();
        if (Type != StockDocumentType.Count)
        {
            throw new DomainException("Only counts have counted quantities.");
        }

        var line = _lines.FirstOrDefault(l => l.ProductId == productId) ?? throw new DomainException("The product is not in this count.");
        if (counted is { } c && c < Quantity.Zero)
        {
            throw new DomainException("A counted quantity can't be negative.");
        }

        line.Counted = counted;
        Touch(now);
    }

    /// <summary>Checks the lines make sense for the document type. Called before posting.</summary>
    public void Validate()
    {
        RequireDraft();
        if (Type == StockDocumentType.Count)
        {
            if (!_lines.Any(l => l.Counted is not null))
            {
                throw new DomainException("Enter at least one counted quantity.");
            }

            return;
        }

        if (_lines.Count == 0)
        {
            throw new DomainException("Add at least one line.");
        }

        if (_lines.Any(l => l.Quantity <= Quantity.Zero || l.QuantityInBase <= Quantity.Zero))
        {
            throw new DomainException("Every line needs a quantity above zero.");
        }

        if (ReversalOfId is not null)
        {
            return; // mirrors a document that was valid when posted
        }

        switch (Type)
        {
            case StockDocumentType.Adjustment when Reason is null:
                throw new DomainException("Choose the reason for the adjustment.");
            case StockDocumentType.Conversion:
                if (_lines.Count(l => l.Direction == StockLineDirection.Out) != 1 || _lines.Count(l => l.Direction == StockLineDirection.In) != 1)
                {
                    throw new DomainException("Open sack / repack needs one product out and one product in.");
                }

                if (_lines[0].ProductId == _lines[1].ProductId)
                {
                    throw new DomainException("Choose two different products.");
                }

                break;
            case StockDocumentType.ServiceTransfer:
                if (Area is null || ToArea is null)
                {
                    throw new DomainException("Choose which service the goods go to.");
                }

                break;
            case StockDocumentType.Opening or StockDocumentType.Delivery:
                if (_lines.Any(l => l.Direction != StockLineDirection.In))
                {
                    throw new DomainException("Opening stock and deliveries only add stock.");
                }

                if (_lines.GroupBy(l => l.ProductId).Any(g => g.Count() > 1) && Type == StockDocumentType.Opening)
                {
                    throw new DomainException("Each product can appear only once in opening stock.");
                }

                break;
        }
    }

    public void MarkPosted(string number, DateTimeOffset now, Guid postedBy, Guid? approvedBy)
    {
        Validate();
        Number = Guard.Required(number, "Document number", 40);
        Status = StockDocumentStatus.Posted;
        PostedAt = Guard.Utc(now, nameof(now));
        PostedBy = Guard.NotEmpty(postedBy, nameof(postedBy));
        ApprovedBy = approvedBy;
        Touch(now);
    }

    /// <summary>Makes this draft the reversal of <paramref name="original"/> (lines are added by the caller).</summary>
    public void MarkAsReversalOf(StockDocument original)
    {
        ArgumentNullException.ThrowIfNull(original);
        RequireDraft();
        ReversalOfId = original.Id;
        (Area, ToArea) = (original.Area, original.ToArea);
        Supplier = original.Supplier;
        SupplierId = original.SupplierId;
        PurchaseOrderId = original.PurchaseOrderId;
        Reference = original.Reference;
        Reason = original.Reason;
        Notes = $"Reversal of {original.Number}";
    }

    public void MarkReversed(DateTimeOffset now)
    {
        if (Status != StockDocumentStatus.Posted)
        {
            throw new DomainException("Only a posted document can be reversed.");
        }

        if (Type == StockDocumentType.Count)
        {
            throw new DomainException("A count can't be reversed. Count again instead.");
        }

        if (Type == StockDocumentType.ServiceTransfer)
        {
            throw new DomainException("To undo it, transfer the goods back.");
        }

        if (ReversalOfId is not null)
        {
            throw new DomainException("A reversal can't be reversed.");
        }

        Status = StockDocumentStatus.Reversed;
        Touch(now);
    }

    private void RequireDraft()
    {
        if (Status != StockDocumentStatus.Draft)
        {
            throw new DomainException("This document is posted and can't be changed.");
        }
    }

    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = Guard.Utc(now, nameof(now));
        RowVersion++;
    }
}

/// <summary>A line of a <see cref="StockDocument"/> (owned).</summary>
public sealed class StockDocumentLine
{
    /// <param name="unitCost">Cost of one <paramref name="unitId"/> as entered (deliveries, opening stock); zero otherwise.</param>
    /// <param name="serials">Serials of the units on this line (Sprint 14); may be fewer than the quantity when some are scanned later.</param>
    public StockDocumentLine(Guid productId, Guid unitId, Quantity quantity, Quantity quantityInBase, Money unitCost,
        StockLineDirection direction, Quantity? expected = null, IReadOnlyList<string>? serials = null, DateOnly? expiresOn = null)
    {
        if (serials is { Count: > 0 })
        {
            if (serials.Count > quantityInBase.Value)
            {
                throw new DomainException("There are more serial numbers than units on the line.");
            }

            SerialText = string.Join('\n', serials);
        }

        ProductId = Guard.NotEmpty(productId, "Product");
        UnitId = Guard.NotEmpty(unitId, "Unit");
        if (!Enum.IsDefined(direction))
        {
            throw new DomainException("Unknown direction.");
        }

        if (unitCost.IsNegative)
        {
            throw new DomainException("A cost can't be negative.");
        }

        Quantity = quantity;
        QuantityInBase = quantityInBase;
        UnitCost = unitCost;
        Direction = direction;
        Expected = expected;
        ExpiresOn = expiresOn is null || direction == StockLineDirection.In ? expiresOn : throw new DomainException("Only goods that come in get an expiration date.");
    }

    private StockDocumentLine() { }

    public int LineNumber { get; internal set; }

    public Guid ProductId { get; private set; }

    public Guid UnitId { get; private set; }

    /// <summary>Quantity in <see cref="UnitId"/> as entered.</summary>
    public Quantity Quantity { get; private set; }

    public Quantity QuantityInBase { get; private set; }

    public Money UnitCost { get; private set; }

    public StockLineDirection Direction { get; private set; }

    /// <summary>Count: on hand (base units) when the count started.</summary>
    public Quantity? Expected { get; private set; }

    /// <summary>Count: counted quantity in base units; null = not counted yet (skipped when posting).</summary>
    public Quantity? Counted { get; internal set; }

    /// <summary>Deliveries and opening stock: the last day these may be sold, as printed on the pack (docs/SPRINT-51.md).</summary>
    public DateOnly? ExpiresOn { get; private set; }

    /// <summary>One serial per row (Sprint 14).</summary>
    public string? SerialText { get; private set; }

    public IReadOnlyList<string> Serials => SerialText?.Split('\n') ?? [];

    /// <summary>Cost of one base unit.</summary>
    public Money UnitCostPerBase => QuantityInBase == Quantity.Zero || Quantity == Quantity.Zero
        ? Money.Zero
        : new Money(UnitCost.Amount * Quantity.Value / QuantityInBase.Value);
}
