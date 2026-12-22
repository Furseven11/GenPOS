using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Domain.Food;

public enum OpenOrderStatus
{
    Open = 0,

    /// <summary>Paid: the order became a sale (<see cref="OpenOrder.SaleId"/>).</summary>
    Paid = 1,

    /// <summary>Cancelled before payment (every item sent to the kitchen was cancelled with a reason).</summary>
    Cancelled = 2,

    /// <summary>Its items were moved into another open order.</summary>
    Merged = 3,
}

/// <summary>
/// An open order (Sprint 08e Step 2): food served first and paid later, kept by number and an optional name
/// ("#23 Juan") instead of a table. It is a working document like a held cart: its lines (with what was sent to the
/// kitchen) are JSON written by the Application layer, and it never uses a sales number until it is paid. Paying turns it
/// into an ordinary, immutable sale. Every item sent to or cancelled from the kitchen is also an append-only
/// <see cref="KitchenTicket"/>.
/// </summary>
public sealed class OpenOrder : Entity, IBranchOwned
{
    public const int NameMaxLength = 40;
    public const int MaxGuests = 500;
    public const int MaxJsonLength = 500_000;
    public const int ReasonMaxLength = 200;

    public OpenOrder(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid userId, int number, string? name, OrderType orderType,
        int guestCount, string linesJson, DateTimeOffset openedAt)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        OpenedBy = Guard.NotEmpty(userId, nameof(userId));
        if (number <= 0)
        {
            throw new DomainException("The order number must be 1 or more.");
        }

        Number = number;
        OpenedAt = Guard.Utc(openedAt, nameof(openedAt));
        Status = OpenOrderStatus.Open;
        Update(name, orderType, guestCount, linesJson, userId, openedAt);
    }

    private OpenOrder() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    /// <summary>The device the order was opened on (orders stay on the device until store-local sync exists).</summary>
    public Guid DeviceId { get; private set; }

    /// <summary>Order number, counted per device and day (#1, #2 …).</summary>
    public int Number { get; private set; }

    /// <summary>Customer's name or a table/marker the store uses ("Juan", "Table 3"); optional.</summary>
    public string? Name { get; private set; }

    public OrderType OrderType { get; private set; }

    public int GuestCount { get; private set; }

    public Guid OpenedBy { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public Guid UpdatedBy { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public OpenOrderStatus Status { get; private set; }

    public Guid? SaleId { get; private set; }

    /// <summary>Paid, cancelled or merged.</summary>
    public DateTimeOffset? ClosedAt { get; private set; }

    public Guid? ClosedBy { get; private set; }

    /// <summary>Why it was cancelled, or the order it was merged into.</summary>
    public string? CloseReason { get; private set; }

    public string LinesJson { get; private set; } = null!;

    public long RowVersion { get; private set; }

    public bool IsOpen => Status == OpenOrderStatus.Open;

    public string Label => Name is null ? $"#{Number}" : $"#{Number} {Name}";

    public void Update(string? name, OrderType orderType, int guestCount, string linesJson, Guid userId, DateTimeOffset at)
    {
        EnsureOpen();
        if (orderType is not (OrderType.DineIn or OrderType.TakeOut or OrderType.Delivery))
        {
            throw new DomainException("Choose dine-in or take-out for the order.");
        }

        if (guestCount < 0 || guestCount > MaxGuests)
        {
            throw new DomainException($"Guests must be 0 to {MaxGuests}.");
        }

        Name = Guard.Optional(name, "Order name", NameMaxLength);
        OrderType = orderType;
        GuestCount = guestCount;
        LinesJson = Guard.Required(linesJson, "Order lines", MaxJsonLength);
        UpdatedBy = Guard.NotEmpty(userId, nameof(userId));
        UpdatedAt = Guard.Utc(at, nameof(at));
        RowVersion++;
    }

    /// <summary>Replaces the lines only (send to kitchen, cancel an item, move items).</summary>
    public void SetLines(string linesJson, Guid userId, DateTimeOffset at) => Update(Name, OrderType, GuestCount, linesJson, userId, at);

    public void MarkPaid(Guid saleId, Guid userId, DateTimeOffset at)
    {
        Close(OpenOrderStatus.Paid, userId, at, null);
        SaleId = Guard.NotEmpty(saleId, nameof(saleId));
    }

    public void Cancel(string reason, Guid userId, DateTimeOffset at) =>
        Close(OpenOrderStatus.Cancelled, userId, at, Guard.Required(reason, "Reason", ReasonMaxLength));

    public void MarkMerged(string intoLabel, Guid userId, DateTimeOffset at) =>
        Close(OpenOrderStatus.Merged, userId, at, Guard.Required($"Merged into {intoLabel}", "Reason", ReasonMaxLength));

    private void Close(OpenOrderStatus status, Guid userId, DateTimeOffset at, string? reason)
    {
        EnsureOpen();
        Status = status;
        ClosedBy = Guard.NotEmpty(userId, nameof(userId));
        ClosedAt = Guard.Utc(at, nameof(at));
        CloseReason = reason;
        UpdatedBy = userId;
        UpdatedAt = at;
        RowVersion++;
    }

    private void EnsureOpen()
    {
        if (Status != OpenOrderStatus.Open)
        {
            throw new DomainException($"Order {Label} is already {Status.ToString().ToLowerInvariant()}.");
        }
    }
}

public enum KitchenTicketKind
{
    /// <summary>Items sent to the kitchen ("Send to kitchen").</summary>
    Order = 1,

    /// <summary>Items cancelled after they were sent (reason and manager approval).</summary>
    Cancel = 2,
}

/// <summary>
/// One printed kitchen ticket for one station (Sprint 08e Step 2). Append-only: it records what was sent to or cancelled
/// from the kitchen, by whom, with the cancel reason and approver. The lines are a JSON snapshot written by the Application
/// layer. A kitchen ticket is never a sales document.
/// </summary>
public sealed class KitchenTicket : Entity, IBranchOwned
{
    public const int StationMaxLength = 40;
    public const int MaxJsonLength = 200_000;

    public KitchenTicket(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid userId, Guid orderId, int number, KitchenTicketKind kind,
        Guid? stationId, string stationName, string linesJson, string? reason, Guid? approvedBy, DateTimeOffset createdAt)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        OrderId = Guard.NotEmpty(orderId, nameof(orderId));
        if (number <= 0)
        {
            throw new DomainException("The ticket number must be 1 or more.");
        }

        if (kind is not (KitchenTicketKind.Order or KitchenTicketKind.Cancel))
        {
            throw new DomainException("Unknown kitchen ticket kind.");
        }

        Number = number;
        Kind = kind;
        StationId = stationId;
        StationName = Guard.Required(stationName, "Station", StationMaxLength);
        LinesJson = Guard.Required(linesJson, "Ticket lines", MaxJsonLength);
        Reason = kind == KitchenTicketKind.Cancel ? Guard.Required(reason, "Reason", OpenOrder.ReasonMaxLength) : null;
        ApprovedBy = approvedBy;
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
    }

    private KitchenTicket() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public Guid OrderId { get; private set; }

    /// <summary>Counted per device and day; the same number goes on every station's slip of one send.</summary>
    public int Number { get; private set; }

    public KitchenTicketKind Kind { get; private set; }

    public Guid? StationId { get; private set; }

    public string StationName { get; private set; } = null!;

    public string LinesJson { get; private set; } = null!;

    public string? Reason { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
}
