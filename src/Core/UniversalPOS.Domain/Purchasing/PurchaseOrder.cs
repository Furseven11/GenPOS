using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Purchasing;

public enum PurchaseOrderStatus
{
    Draft = 1,
    Ordered = 2,
    PartlyReceived = 3,
    Received = 4,
    Cancelled = 5,
}

/// <summary>
/// What the store asked a supplier to deliver. It never changes stock: receiving turns the open quantities into a
/// delivery stock document, which does (Sprint 04 rules: cost lot per line, weighted average).
/// </summary>
public sealed class PurchaseOrder : AuditableEntity, ITenantOwned
{
    public const int MaxLines = 500;
    private readonly List<PurchaseOrderLine> _lines = [];

    public PurchaseOrder(Guid id, Guid tenantId, Guid branchId, Guid deviceId, string number, Guid supplierId, DateOnly? expectedOn, string? notes,
        DateTimeOffset createdAt, Guid createdBy)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        Number = Guard.Required(number, "PO number", 30);
        SupplierId = Guard.NotEmpty(supplierId, nameof(supplierId));
        ExpectedOn = expectedOn;
        Notes = Guard.Optional(notes, "Notes", 300);
        Status = PurchaseOrderStatus.Draft;
    }

    private PurchaseOrder() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    /// <summary><c>PO-0001</c> …, per store.</summary>
    public string Number { get; private set; } = null!;

    public Guid SupplierId { get; private set; }

    public DateOnly? ExpectedOn { get; private set; }

    public string? Notes { get; private set; }

    public PurchaseOrderStatus Status { get; private set; }

    public DateTimeOffset? OrderedAt { get; private set; }

    public IReadOnlyList<PurchaseOrderLine> Lines => _lines;

    public bool IsOpen => Status is PurchaseOrderStatus.Ordered or PurchaseOrderStatus.PartlyReceived;

    public Money ExpectedTotal => new(_lines.Sum(l => decimal.Round(l.QuantityOrdered.Value * l.ExpectedUnitCost.Amount, 2)));

    /// <summary>Replaces the lines and header while the PO is a draft.</summary>
    public void Edit(Guid supplierId, DateOnly? expectedOn, string? notes, IEnumerable<PurchaseOrderLine> lines, DateTimeOffset now)
    {
        if (Status != PurchaseOrderStatus.Draft)
        {
            throw new DomainException("Only a draft purchase order can be changed.");
        }

        var list = lines.ToList();
        if (list.Count > MaxLines)
        {
            throw new DomainException($"A purchase order has at most {MaxLines} lines.");
        }

        if (list.GroupBy(l => (l.ProductId, l.UnitId)).Any(g => g.Count() > 1))
        {
            throw new DomainException("Each product and unit appears once on a purchase order.");
        }

        SupplierId = Guard.NotEmpty(supplierId, nameof(supplierId));
        ExpectedOn = expectedOn;
        Notes = Guard.Optional(notes, "Notes", 300);
        _lines.Clear();
        var n = 1;
        foreach (var l in list)
        {
            l.Number(n++);
            _lines.Add(l);
        }

        Touch(now);
    }

    public void MarkOrdered(DateTimeOffset now)
    {
        if (Status != PurchaseOrderStatus.Draft)
        {
            throw new DomainException("This purchase order was already sent.");
        }

        if (_lines.Count == 0)
        {
            throw new DomainException("Add at least one item.");
        }

        Status = PurchaseOrderStatus.Ordered;
        OrderedAt = Guard.Utc(now, nameof(now));
        Touch(now);
    }

    /// <summary>Adds received quantities (from a posted delivery) and moves the status.</summary>
    public void Receive(IReadOnlyDictionary<int, Quantity> quantitiesByLine, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(quantitiesByLine);
        if (!IsOpen)
        {
            throw new DomainException("Only an ordered purchase order can be received.");
        }

        foreach (var (lineNumber, quantity) in quantitiesByLine)
        {
            var line = _lines.FirstOrDefault(l => l.LineNumber == lineNumber) ?? throw new DomainException($"Line {lineNumber} is not on this order.");
            line.AddReceived(quantity);
        }

        Status = _lines.All(l => l.Open == Quantity.Zero) ? PurchaseOrderStatus.Received : PurchaseOrderStatus.PartlyReceived;
        Touch(now);
    }

    /// <summary>Takes back quantities of a reversed delivery.</summary>
    public void Unreceive(IReadOnlyDictionary<int, Quantity> quantitiesByLine, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(quantitiesByLine);
        foreach (var (lineNumber, quantity) in quantitiesByLine)
        {
            _lines.FirstOrDefault(l => l.LineNumber == lineNumber)?.AddReceived(-quantity);
        }

        if (Status != PurchaseOrderStatus.Cancelled)
        {
            Status = _lines.All(l => l.QuantityReceived == Quantity.Zero) ? PurchaseOrderStatus.Ordered
                : _lines.All(l => l.Open == Quantity.Zero) ? PurchaseOrderStatus.Received : PurchaseOrderStatus.PartlyReceived;
        }

        Touch(now);
    }

    /// <summary>Closes the order; what was received stays received.</summary>
    public void Cancel(DateTimeOffset now)
    {
        if (Status is PurchaseOrderStatus.Received or PurchaseOrderStatus.Cancelled)
        {
            throw new DomainException("This purchase order is already closed.");
        }

        Status = PurchaseOrderStatus.Cancelled;
        Touch(now);
    }
}

public sealed class PurchaseOrderLine
{
    public PurchaseOrderLine(Guid productId, Guid unitId, Quantity quantityOrdered, Money expectedUnitCost)
    {
        ProductId = Guard.NotEmpty(productId, nameof(productId));
        UnitId = Guard.NotEmpty(unitId, nameof(unitId));
        if (quantityOrdered <= Quantity.Zero)
        {
            throw new DomainException("Order quantities must be more than zero.");
        }

        if (expectedUnitCost.IsNegative)
        {
            throw new DomainException("A cost can't be negative.");
        }

        QuantityOrdered = quantityOrdered;
        ExpectedUnitCost = expectedUnitCost;
    }

    private PurchaseOrderLine() { }

    public int LineNumber { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid UnitId { get; private set; }

    public Quantity QuantityOrdered { get; private set; }

    public Quantity QuantityReceived { get; private set; }

    public Money ExpectedUnitCost { get; private set; }

    /// <summary>Still to come (never negative; extra received counts as fully received).</summary>
    public Quantity Open => QuantityReceived >= QuantityOrdered ? Quantity.Zero : QuantityOrdered - QuantityReceived;

    internal void Number(int lineNumber) => LineNumber = lineNumber;

    internal void AddReceived(Quantity quantity)
    {
        var after = QuantityReceived + quantity;
        QuantityReceived = after < Quantity.Zero ? Quantity.Zero : after;
    }
}
