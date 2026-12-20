using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Food;

public static class OpenOrderEvents
{
    public const string Saved = "food.open_order.saved";
    public const string Closed = "food.open_order.closed";
    public const string KitchenTicket = "food.kitchen_ticket.created";
}

/// <summary>
/// One item on an open order, as kept in the order's JSON (Sprint 08e Step 2). Name and unit are snapshots for the kitchen
/// ticket. A sent line keeps its product, unit, quantity and note; cancelling part of it raises <see cref="CancelledQuantity"/>.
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
    DateTimeOffset AddedAt)
{
    public decimal ActiveQuantity => Quantity - CancelledQuantity;

    public bool IsSent => SentAt is not null;

    public bool IsLive => ActiveQuantity > 0;
}

/// <summary>What an open order keeps besides its lines (no SC/PWD details: those are entered at payment).</summary>
public sealed record OrderData(
    IReadOnlyList<OrderLineData> Lines,
    PriceMode PriceMode = PriceMode.Auto,
    decimal SaleDiscount = 0,
    bool SaleDiscountPercent = false,
    string? CustomerName = null,
    Guid? CustomerId = null);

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
    string OpenedByName);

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
    bool KitchenTickets);

/// <summary>One printed kitchen ticket for a station; the app sends it to that station's printer on this device.</summary>
public sealed record KitchenTicketPrint(Guid? StationId, string StationName, ReceiptDocument Document);

public sealed record OpenOrderResult(OpenOrderView? Order, IReadOnlyList<KitchenTicketPrint> Tickets);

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
    string? ApprovedBy = null);
