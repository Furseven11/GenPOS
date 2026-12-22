using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Food;

public static class OpenOrderEvents
{
    public const string Saved = "food.open_order.saved";
    public const string Closed = "food.open_order.closed";
    /// <summary>A fast order moved on the ready list (docs/SPRINT-12.md §4).</summary>
    public const string Kitchen = "food.open_order.kitchen";
    public const string KitchenTicket = "food.kitchen_ticket.created";
}

/// <summary>
/// One item on an open order, as kept in the order's JSON (Sprint 08e Step 2). Name and unit are snapshots for the kitchen
/// ticket. A sent line keeps its product, unit, quantity and note; cancelling part of it raises <see cref="CancelledQuantity"/>.
/// Paying part of it on a split bill (Step 3) raises <see cref="PaidQuantity"/>.
/// </summary>
public sealed record OrderLineData(
    Guid Id,
    Guid ProductId,
    Guid UnitId,
    decimal Quantity,
    string Name,
    string UnitCode,
    string? Note,
    Guid? AddOnOfId,
    Guid? AddOnGroupId,
    decimal? OverridePrice,
    decimal Discount,
    bool DiscountPercent,
    decimal? Amount,
    DateTimeOffset? SentAt,
    int? TicketNumber,
    decimal CancelledQuantity,
    Guid AddedBy,
    DateTimeOffset AddedAt,
    decimal PaidQuantity = 0)
{
    /// <summary>Still to serve and pay: not cancelled and not yet paid on a split bill.</summary>
    public decimal ActiveQuantity => Quantity - CancelledQuantity - PaidQuantity;

    public bool IsSent => SentAt is not null;

    public bool IsLive => ActiveQuantity > 0;
}

/// <summary>What an open order keeps besides its lines (no SC/PWD details: those are entered at payment).</summary>
/// <param name="Payments">Split bills already paid (Step 3).</param>
/// <param name="BillPrints">How many times the bill was printed; from the second print it is marked BILL REPRINT.</param>
public sealed record OrderData(
    IReadOnlyList<OrderLineData> Lines,
    PriceMode PriceMode = PriceMode.Auto,
    decimal SaleDiscount = 0,
    bool SaleDiscountPercent = false,
    string? CustomerName = null,
    Guid? CustomerId = null,
    IReadOnlyList<OrderPayment>? Payments = null,
    int BillPrints = 0,
    DateTimeOffset? BillPrintedAt = null,
    Guid? ChannelId = null,
    string? ChannelOrderId = null)
{
    public IReadOnlyList<OrderPayment> PaymentList => Payments ?? [];
}

/// <summary>One bill paid on an open order (a sale), for split bills.</summary>
public sealed record OrderPayment(Guid SaleId, string Number, string? SeriesNumber, decimal Total, DateTimeOffset PaidAt);

/// <summary>An open order in the Orders list.</summary>
/// <param name="Total">Priced now; null when an item can no longer be priced (e.g. no price).</param>
/// <param name="UnsentCount">Items not yet sent to the kitchen.</param>
public sealed record OpenOrderRow(
    Guid Id,
    string Label,
    OrderType OrderType,
    int GuestCount,
    DateTimeOffset OpenedAt,
    int ItemCount,
    decimal? Total,
    int UnsentCount,
    string OpenedByName,
    bool BillPrinted = false,
    decimal Paid = 0);

/// <summary>An open order loaded into the till: the cart (lines carry their order-line id and sent time) and the details.</summary>
public sealed record OpenOrderView(
    Guid Id,
    int Number,
    string? Name,
    string Label,
    OrderType OrderType,
    int GuestCount,
    DateTimeOffset OpenedAt,
    long Version,
    CartInput Cart,
    int UnsentCount,
    bool KitchenTickets,
    int BillPrints = 0,
    IReadOnlyList<OrderPayment>? Payments = null);

/// <summary>One printed kitchen ticket for a station; the app sends it to that station's printer on this device.</summary>
public sealed record KitchenTicketPrint(Guid? StationId, string StationName, ReceiptDocument Document);

public sealed record OpenOrderResult(OpenOrderView? Order, IReadOnlyList<KitchenTicketPrint> Tickets);

/// <summary>Prints the bill of an open order (Step 3), priced with the till's SC/PWD entry when there is one.</summary>
/// <param name="Picks">Group SC/PWD by picked items: the ticks per order line, as on the till.</param>
public sealed record PrintBillCommand(Guid OrderId, Compliance.SpecialDiscountInput? Special = null,
    IReadOnlyDictionary<Guid, IReadOnlyList<SpecialPick>>? Picks = null);

public sealed record BillResult(ReceiptDocument Document, decimal Total, int Prints, OpenOrderView Order);

/// <summary>What a bill prints: the order and its priced cart (no invoice series: a bill is not a sales document).</summary>
public sealed record BillData(
    DocumentHeaderData Header,
    string OrderLabel,
    OrderType OrderType,
    int GuestCount,
    string ServerName,
    DateTimeOffset LocalTime,
    bool Reprint,
    PricedCart Cart,
    IReadOnlyList<OrderPayment> Paid,
    string? SpecialLine,
    string? Channel = null);

/// <summary>Store name and address for a bill header.</summary>
public sealed record DocumentHeaderData(string BusinessName, string StoreName, string? Address);

/// <summary>Creates (no <paramref name="OrderId"/>) or updates an open order with the till's cart.</summary>
/// <param name="Version">The order's version as loaded; a stale version is refused.</param>
public sealed record SaveOpenOrderCommand(Guid? OrderId, string? Name, OrderType OrderType, int GuestCount, CartInput Cart, long? Version = null);

public sealed record CancelOrderLineCommand(Guid OrderId, Guid LineId, decimal Quantity, string Reason, Guid? ApprovalId = null);

public sealed record CancelOpenOrderCommand(Guid OrderId, string Reason, Guid? ApprovalId = null);

public sealed record MergeOrdersCommand(Guid FromOrderId, Guid IntoOrderId, Guid? ApprovalId = null);

/// <summary>Moves one item (with its add-ons) to another open order, or to a new order when <paramref name="IntoOrderId"/> is null.</summary>
public sealed record MoveOrderLineCommand(Guid FromOrderId, Guid LineId, Guid? IntoOrderId, string? NewOrderName = null, Guid? ApprovalId = null);

/// <summary>One item on a kitchen ticket (JSON snapshot on the ticket row).</summary>
public sealed record KitchenTicketLine(Guid LineId, decimal Quantity, string UnitCode, string Name, string? Note, IReadOnlyList<string> AddOns,
    string? ForItem = null);

/// <summary>What a kitchen ticket prints.</summary>
public sealed record KitchenTicketData(
    string StationName,
    bool IsCancel,
    int TicketNumber,
    string OrderLabel,
    OrderType OrderType,
    int GuestCount,
    string ServerName,
    DateTimeOffset LocalTime,
    IReadOnlyList<KitchenTicketLine> Lines,
    string? Reason = null,
    string? ApprovedBy = null,
    bool Reprint = false);
