using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Inventory;

public enum StockTransferStatus
{
    /// <summary>Being prepared on the sending device; nothing has left yet.</summary>
    Draft = 1,

    /// <summary>Left the sending store, not counted by the receiving store yet.</summary>
    OnTheWay = 2,

    /// <summary>Some of it was counted and the receiver said the rest is coming.</summary>
    PartlyReceived = 3,

    /// <summary>The receiver finished counting and something is missing; the sending store settles it.</summary>
    Difference = 4,

    Completed = 5,
    Cancelled = 6,
}

public enum StockTransferEntryType
{
    /// <summary>The receiving store counted goods in.</summary>
    Receipt = 1,

    /// <summary>Takes back one receipt (the same transfer was received twice, or received after it was cancelled).</summary>
    ReceiptReversal = 2,

    /// <summary>Missing goods that never left: back into the sending store's stock.</summary>
    PutBack = 3,

    /// <summary>Missing or damaged goods the sending store carries as a loss.</summary>
    Loss = 4,

    /// <summary>The sending store called the transfer off before it was received.</summary>
    Cancellation = 5,
}

/// <summary>What two offline devices can cause and nobody can prevent; the portal shows it and a manager corrects it.</summary>
public enum StockTransferProblem
{
    None = 0,

    /// <summary>More was received (or settled) than was sent, usually because two devices received the same transfer.</summary>
    ReceivedTwice = 1,

    ReceivedAfterCancel = 2,
}

/// <summary>
/// Goods moving from one store of the business to another (docs/SPRINT-13.md). The sending store records what leaves; the
/// receiving store counts what arrives. What happened after sending is a list of append-only <see cref="StockTransferEntry"/>
/// rows, and the status and totals are always worked out from them, so both stores and the server reach the same result
/// whatever order the entries arrive in. Product names, units and store names are snapshots: a transfer can be shown before
/// the product itself has been downloaded.
/// </summary>
public sealed class StockTransfer : Entity, ITenantOwned
{
    public const int MaxLines = 200;

    private readonly List<StockTransferLine> _lines = [];
    private readonly List<StockTransferEntry> _entries = [];

    public StockTransfer(Guid id, Guid tenantId, Guid fromBranchId, Guid fromDeviceId, DateTimeOffset now, Guid createdBy)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        FromBranchId = Guard.NotEmpty(fromBranchId, nameof(fromBranchId));
        FromDeviceId = Guard.NotEmpty(fromDeviceId, nameof(fromDeviceId));
        CreatedAt = Guard.Utc(now, nameof(now));
        CreatedBy = Guard.NotEmpty(createdBy, nameof(createdBy));
        UpdatedAt = CreatedAt;
        Status = StockTransferStatus.Draft;
    }

    private StockTransfer() { }

    public Guid TenantId { get; private set; }

    public Guid FromBranchId { get; private set; }

    /// <summary>Only this device may put the goods back into stock: stock on hand is kept per device.</summary>
    public Guid FromDeviceId { get; private set; }

    public Guid ToBranchId { get; private set; }

    /// <summary>The service it leaves, and the one it goes into at the other branch (docs/SPRINT-39.md); null = each item's own service.</summary>
    public BusinessArea? Area { get; private set; }

    public string FromStoreName { get; private set; } = string.Empty;

    public string ToStoreName { get; private set; } = string.Empty;

    public StockTransferStatus Status { get; private set; }

    public StockTransferProblem Problem { get; private set; }

    /// <summary>Given when sent, e.g. TRF-1A2B3C4D-000012.</summary>
    public string? Number { get; private set; }

    public string? Notes { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? SentAt { get; private set; }

    public Guid? SentBy { get; private set; }

    public string? SentByName { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    public long RowVersion { get; private set; } = 1;

    public IReadOnlyList<StockTransferLine> Lines => _lines;

    public IReadOnlyList<StockTransferEntry> Entries => _entries;

    public bool IsDraft => Status == StockTransferStatus.Draft;

    /// <summary>The receiving store can still count goods in.</summary>
    public bool CanReceive => Status is StockTransferStatus.OnTheWay or StockTransferStatus.PartlyReceived or StockTransferStatus.Difference;

    /// <summary>Goods that left and are neither counted in nor settled, at the sending store's cost.</summary>
    public Money ValueOpen => Status is StockTransferStatus.Draft or StockTransferStatus.Cancelled
        ? Money.Zero
        : new Money(_lines.Sum(l => Math.Max(0m, l.Open.Value) * l.UnitCost.Amount));

    public Money ValueSent => new(_lines.Sum(l => l.QuantityInBase.Value * l.UnitCost.Amount));

    public Money ValueLost => new(_lines.Sum(l => l.Lost.Value * l.UnitCost.Amount));

    public void SetDraft(Guid toBranchId, string fromStoreName, string toStoreName, string? notes, IEnumerable<StockTransferLine> lines,
        DateTimeOffset now, BusinessArea? area = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        RequireDraft();
        Area = area is null || ServiceRules.IsOne(area.Value) ? area : throw new DomainException("Choose one service.");
        if (Guard.NotEmpty(toBranchId, "The receiving branch") == FromBranchId)
        {
            throw new DomainException("Choose another branch to send to.");
        }

        var list = lines.ToList();
        if (list.Count > MaxLines)
        {
            throw new DomainException($"A transfer can have at most {MaxLines} lines.");
        }

        ToBranchId = toBranchId;
        FromStoreName = Guard.Required(fromStoreName, "Branch name", 200);
        ToStoreName = Guard.Required(toStoreName, "Branch name", 200);
        Notes = Guard.Optional(notes, "Notes", 300);
        for (var i = 0; i < list.Count; i++)
        {
            list[i].LineNumber = i + 1;
        }

        _lines.Clear();
        _lines.AddRange(list);
        Touch(now);
    }

    public void Validate()
    {
        RequireDraft();
        if (ToBranchId == Guid.Empty)
        {
            throw new DomainException("Choose the branch to send to.");
        }

        if (_lines.Count == 0)
        {
            throw new DomainException("Add at least one item.");
        }
    }

    /// <summary>The goods leave. <paramref name="unitCosts"/> is the average cost of one base unit by line number.</summary>
    public void MarkSent(string number, IReadOnlyDictionary<int, Money> unitCosts, DateTimeOffset now, Guid sentBy, string? sentByName, Guid? approvedBy)
    {
        ArgumentNullException.ThrowIfNull(unitCosts);
        Validate();
        foreach (var line in _lines)
        {
            line.UnitCost = unitCosts[line.LineNumber];
        }

        Number = Guard.Required(number, "Transfer number", 40);
        SentAt = Guard.Utc(now, nameof(now));
        SentBy = Guard.NotEmpty(sentBy, nameof(sentBy));
        SentByName = Cut(sentByName);
        ApprovedBy = approvedBy;
        Status = StockTransferStatus.OnTheWay;
        Touch(now);
    }

    /// <summary>Goods counted in must be open on their line; zero is fine only when the count is finished ("nothing arrived").</summary>
    public void CheckReceipt(IReadOnlyCollection<StockTransferEntryLine> lines, bool moreComing)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (Status == StockTransferStatus.Cancelled)
        {
            throw new DomainException("The sending branch cancelled this transfer.");
        }

        if (!CanReceive)
        {
            throw new DomainException("This transfer is already received.");
        }

        CheckOpen(lines, "Only {0} {1} of {2} is still expected. If more arrived, the sending branch makes another transfer for it.");
        if (moreComing && lines.All(l => l.QuantityInBase == Quantity.Zero))
        {
            throw new DomainException("Enter what arrived first.");
        }
    }

    /// <summary>Settling is for goods missing after the receiving store finished counting.</summary>
    public void CheckSettlement(IReadOnlyCollection<StockTransferEntryLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (Status != StockTransferStatus.Difference)
        {
            throw new DomainException("There is no difference to settle on this transfer.");
        }

        if (lines.All(l => l.QuantityInBase == Quantity.Zero))
        {
            throw new DomainException("Enter what to put back or record as a loss.");
        }

        CheckOpen(lines, "Only {0} {1} of {2} is missing.");
    }

    public void CheckCancel()
    {
        switch (Status)
        {
            case StockTransferStatus.Draft:
                throw new DomainException("This transfer was not sent yet. Delete the draft instead.");
            case StockTransferStatus.Cancelled:
                throw new DomainException("This transfer is already cancelled.");
        }

        if (_entries.Count > 0)
        {
            throw new DomainException("The other branch already received this transfer, so it can't be cancelled. Ask them to send the goods back.");
        }
    }

    /// <summary>Only a flagged transfer has a receipt taken back; otherwise goods return with a new transfer.</summary>
    public StockTransferEntry CheckReceiptReversal(Guid receiptId)
    {
        var receipt = _entries.FirstOrDefault(e => e.Id == receiptId && e.Type == StockTransferEntryType.Receipt)
            ?? throw new DomainException("Receipt not found.");
        if (Problem == StockTransferProblem.None)
        {
            throw new DomainException("A receipt can't be changed. To return goods, make a new transfer to the other branch.");
        }

        if (IsReversed(receipt))
        {
            throw new DomainException("This receipt was already taken back.");
        }

        return receipt;
    }

    /// <summary>Serials of a line that are neither received, put back nor lost yet (Sprint 14).</summary>
    public IReadOnlyList<string> SerialsOpen(int lineNumber)
    {
        var line = _lines.FirstOrDefault(l => l.LineNumber == lineNumber);
        if (line is null || line.Serials.Count == 0)
        {
            return [];
        }

        var done = _entries.Where(e => e.Type is StockTransferEntryType.PutBack or StockTransferEntryType.Loss
                                       || (e.Type == StockTransferEntryType.Receipt && !IsReversed(e)))
            .SelectMany(e => e.Lines).Where(l => l.LineNumber == lineNumber).SelectMany(l => l.Serials).ToHashSet(StringComparer.Ordinal);
        return line.Serials.Where(s => !done.Contains(s)).ToList();
    }

    /// <summary>
    /// The units that leave when this receipt is taken back. One that another receipt holds too was received twice, and is really there.
    /// </summary>
    public IReadOnlyList<string> SerialsOnlyIn(StockTransferEntry receipt, int lineNumber)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var others = _entries.Where(e => e.Type == StockTransferEntryType.Receipt && e.Id != receipt.Id && !IsReversed(e))
            .SelectMany(e => e.Lines).Where(l => l.LineNumber == lineNumber).SelectMany(l => l.Serials).ToHashSet(StringComparer.Ordinal);
        return receipt.Lines.Where(l => l.LineNumber == lineNumber).SelectMany(l => l.Serials).Where(s => !others.Contains(s)).ToList();
    }

    public bool IsReversed(StockTransferEntry receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        return _entries.Any(e => e.Type == StockTransferEntryType.ReceiptReversal && e.ReversalOfId == receipt.Id);
    }

    /// <summary>
    /// Adds what happened and works out the status again. Applying the same entry twice changes nothing. It never refuses an
    /// entry from another device: that already happened there, so a clash shows as a <see cref="Problem"/> instead.
    /// </summary>
    /// <returns>False when the entry was already there.</returns>
    public bool Apply(StockTransferEntry entry, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (IsDraft)
        {
            throw new DomainException("A draft transfer has no receipts.");
        }

        if (_entries.Any(e => e.Id == entry.Id))
        {
            return false;
        }

        _entries.Add(entry);
        Recompute();
        Touch(now);
        return true;
    }

    private void Recompute()
    {
        var reversed = _entries.Where(e => e.Type == StockTransferEntryType.ReceiptReversal && e.ReversalOfId is not null)
            .Select(e => e.ReversalOfId!.Value).ToHashSet();
        var receipts = _entries.Where(e => e.Type == StockTransferEntryType.Receipt && !reversed.Contains(e.Id)).ToList();
        foreach (var line in _lines)
        {
            line.Received = Sum(receipts, line.LineNumber);
            line.PutBack = Sum(_entries.Where(e => e.Type == StockTransferEntryType.PutBack), line.LineNumber);
            line.Lost = Sum(_entries.Where(e => e.Type == StockTransferEntryType.Loss), line.LineNumber);
        }

        var last = receipts.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).LastOrDefault();
        var cancelled = _entries.Any(e => e.Type == StockTransferEntryType.Cancellation);
        Status = cancelled ? StockTransferStatus.Cancelled
            : _lines.All(l => l.Open <= Quantity.Zero) ? StockTransferStatus.Completed
            : last is null ? StockTransferStatus.OnTheWay
            : last.MoreComing ? StockTransferStatus.PartlyReceived
            : StockTransferStatus.Difference;
        Problem = cancelled && _lines.Any(l => l.Received > Quantity.Zero) ? StockTransferProblem.ReceivedAfterCancel
            : !cancelled && _lines.Any(l => l.Open < Quantity.Zero) ? StockTransferProblem.ReceivedTwice
            : StockTransferProblem.None;
    }

    private static Quantity Sum(IEnumerable<StockTransferEntry> entries, int lineNumber) =>
        new(entries.SelectMany(e => e.Lines).Where(l => l.LineNumber == lineNumber).Sum(l => l.QuantityInBase.Value));

    private void CheckOpen(IReadOnlyCollection<StockTransferEntryLine> lines, string message)
    {
        foreach (var group in lines.GroupBy(l => l.LineNumber))
        {
            var line = _lines.FirstOrDefault(l => l.LineNumber == group.Key) ?? throw new DomainException("The item is not on this transfer.");
            if (group.Sum(l => l.QuantityInBase.Value) > line.Open.Value)
            {
                throw new DomainException(string.Format(System.Globalization.CultureInfo.InvariantCulture, message, line.Open, line.BaseUnitCode,
                    line.ProductName));
            }
        }
    }

    private void RequireDraft()
    {
        if (Status != StockTransferStatus.Draft)
        {
            throw new DomainException("This transfer was sent and can't be changed.");
        }
    }

    internal static string? Cut(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim() is var t && t.Length > 100 ? t[..100] : name.Trim();

    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = Guard.Utc(now, nameof(now));
        RowVersion++;
    }
}

/// <summary>One item of a <see cref="StockTransfer"/> (owned). Quantities other than the entered one are in base units.</summary>
public sealed class StockTransferLine
{
    /// <param name="unitSize">Base units in one <paramref name="unitId"/> (a 25 KG sack = 25).</param>
    /// <param name="unitCost">Cost of one base unit; zero until the goods are sent.</param>
    /// <param name="serials">Serial of each unit sent (Sprint 14).</param>
    public StockTransferLine(Guid productId, string sku, string productName, Guid unitId, string unitCode, Quantity unitSize, string baseUnitCode,
        Quantity quantityInBase, Money unitCost, IReadOnlyList<string>? serials = null)
    {
        SerialText = serials is { Count: > 0 } ? string.Join('\n', serials) : null;
        ProductId = Guard.NotEmpty(productId, nameof(productId));
        UnitId = Guard.NotEmpty(unitId, nameof(unitId));
        Sku = Guard.Required(sku, "SKU", 60);
        ProductName = Guard.Required(productName, "Product name", 200);
        UnitCode = Guard.Required(unitCode, "Unit", 20);
        BaseUnitCode = Guard.Required(baseUnitCode, "Unit", 20);
        if (unitSize <= Quantity.Zero || quantityInBase <= Quantity.Zero)
        {
            throw new DomainException($"{ProductName}: the quantity must be more than zero.");
        }

        if (unitCost.IsNegative)
        {
            throw new DomainException("A cost can't be negative.");
        }

        UnitSize = unitSize;
        QuantityInBase = quantityInBase;
        UnitCost = unitCost;
    }

    private StockTransferLine() { }

    public int LineNumber { get; internal set; }

    public Guid ProductId { get; private set; }

    public string Sku { get; private set; } = null!;

    public string ProductName { get; private set; } = null!;

    public Guid UnitId { get; private set; }

    public string UnitCode { get; private set; } = null!;

    public Quantity UnitSize { get; private set; }

    public string BaseUnitCode { get; private set; } = null!;

    public Quantity QuantityInBase { get; private set; }

    public Money UnitCost { get; internal set; }

    public Quantity Received { get; internal set; }

    public Quantity PutBack { get; internal set; }

    public Quantity Lost { get; internal set; }

    /// <summary>Sent and not yet counted in, put back or lost. Below zero when it was received twice.</summary>
    public Quantity Open => QuantityInBase - Received - PutBack - Lost;

    /// <summary>One serial per row (Sprint 14).</summary>
    public string? SerialText { get; private set; }

    public IReadOnlyList<string> Serials => SerialText?.Split('\n') ?? [];

    /// <summary>A base quantity in the unit the sender chose.</summary>
    public Quantity InUnit(Quantity quantityInBase) => new(quantityInBase.Value / UnitSize.Value);
}

/// <summary>Something that happened to a sent transfer. Append-only.</summary>
public sealed class StockTransferEntry
{
    private readonly List<StockTransferEntryLine> _lines = [];

    public StockTransferEntry(Guid id, StockTransferEntryType type, Guid branchId, Guid deviceId, Guid userId, string? userName, Guid? approvedBy,
        bool moreComing, Guid? reversalOfId, string? note, DateTimeOffset occurredAt, IEnumerable<StockTransferEntryLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        Id = Guard.ValidId(id, nameof(id));
        if (!Enum.IsDefined(type))
        {
            throw new DomainException("Unknown transfer entry.");
        }

        if (type == StockTransferEntryType.ReceiptReversal && reversalOfId is null)
        {
            throw new DomainException("Say which receipt is taken back.");
        }

        Type = type;
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        UserName = StockTransfer.Cut(userName);
        ApprovedBy = approvedBy;
        MoreComing = type == StockTransferEntryType.Receipt && moreComing;
        ReversalOfId = reversalOfId;
        Note = Guard.Optional(note, "Note", 300);
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        _lines.AddRange(lines.Where(l => l.QuantityInBase != Quantity.Zero));
    }

    private StockTransferEntry() { }

    public Guid Id { get; private set; }

    public StockTransferEntryType Type { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public string? UserName { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    /// <summary>Receipt: the rest is coming in another trip.</summary>
    public bool MoreComing { get; private set; }

    public Guid? ReversalOfId { get; private set; }

    public string? Note { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public IReadOnlyList<StockTransferEntryLine> Lines => _lines;
}

public sealed class StockTransferEntryLine
{
    public StockTransferEntryLine(int lineNumber, Quantity quantityInBase, IReadOnlyList<string>? serials = null)
    {
        SerialText = serials is { Count: > 0 } ? string.Join('\n', serials) : null;
        if (quantityInBase < Quantity.Zero)
        {
            throw new DomainException("A quantity can't be negative.");
        }

        LineNumber = lineNumber;
        QuantityInBase = quantityInBase;
    }

    private StockTransferEntryLine() { }

    public int LineNumber { get; private set; }

    public Quantity QuantityInBase { get; private set; }

    /// <summary>Which units, one serial per row (Sprint 14).</summary>
    public string? SerialText { get; private set; }

    public IReadOnlyList<string> Serials => SerialText?.Split('\n') ?? [];
}
