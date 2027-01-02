using UniversalPOS.Contracts.StoreOrders;
using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.Application.StoreOrders;

/// <summary>What this device knows about the branch's QR orders, as the server told it last.</summary>
/// <param name="Held">What accepted orders hold, for the counters that did not get the orders.</param>
public sealed record StoreOrderTillState(StoreOrderRulesDto Rules, IReadOnlyList<StoreHoldDto> Held, DateTimeOffset? PausedUntil = null)
{
    public bool IsOrderingCounter(Guid deviceId) => Rules.CounterId == deviceId;
}

// ---- What the customer's page gets ----
public sealed record StoreMenuCategory(string Id, string Name);

public sealed record StoreMenuItem(string Key, string Name, decimal Price, string? Photo, bool SoldOut, string? Category);

public sealed record StoreMenu(IReadOnlyList<StoreMenuCategory> Categories, IReadOnlyList<StoreMenuItem> Items);

public sealed record StoreCartLine(string? Key, int Quantity);

public sealed record StoreCart(IReadOnlyList<StoreCartLine>? Lines);

/// <param name="State">"ok", "soldOut", "few" (not that many left) or "gone".</param>
public sealed record StoreCheckedLine(string Key, string? Name, decimal Price, int Quantity, string? Photo, string State, decimal Amount);

public sealed record StoreChecked(IReadOnlyList<StoreCheckedLine> Lines, decimal Total);

/// <param name="PickUpAt">Minutes after midnight, today at the branch.</param>
/// <param name="Total">What the customer saw.</param>
public sealed record StoreOrderRequest(Guid RequestId, string? Name, string? Mobile, int PickUpAt, decimal Total, IReadOnlyList<StoreCartLine>? Lines);

public sealed record StoreOrderViewItem(string Key, string Name, int Quantity, decimal Price, decimal Amount, string? Photo, bool Available);

/// <summary>One order as anyone with its link sees it: no name and no number.</summary>
public sealed record StoreOrderView(string Store, string Code, string State, string Branch, string? Address, int PickUpAt, int? HeldUntil, int AnswerMinutes, decimal Total,
    int Count, bool CanCancel, IReadOnlyList<StoreOrderViewItem> Items);

/// <summary>What customers' phones can ask of the counter that gets a branch's QR orders. Refusals are <see cref="StoreOrderRefusedException"/>.</summary>
public interface IStoreOrderCounter
{
    Task<StoreMenu> MenuAsync(CancellationToken cancellationToken = default);

    Task<StoreChecked> CheckAsync(StoreCart cart, CancellationToken cancellationToken = default);

    Task<(string Code, string Link)> SubmitAsync(StoreOrderRequest request, string poster, string phone, CancellationToken cancellationToken = default);

    Task<StoreOrderView> StatusAsync(string link, string phone, CancellationToken cancellationToken = default);

    Task CancelAsync(string link, string phone, CancellationToken cancellationToken = default);
}

public enum StoreOrderRefusal
{
    /// <summary>Orders are off, paused or outside the hours.</summary>
    Closed,
    Changed,
    Busy,

    /// <summary>This phone has orders waiting already.</summary>
    Mine,

    /// <summary>The customer can put it right; the message says how.</summary>
    Invalid,
    Gone,

    /// <summary>Paid and picked up.</summary>
    Done,
}

public sealed class StoreOrderRefusedException(StoreOrderRefusal reason, string? message = null, Exception? innerException = null)
    : Exception(message ?? reason.ToString(), innerException)
{
    public StoreOrderRefusal Reason { get; } = reason;
}

// ---- What the staff sees ----
public sealed record StoreOrderRow(Guid Id, string Code, string Name, StoreOrderStatus Status, int ItemCount, decimal Total, string PickUp, string Note, bool HasMobile);

public sealed record StoreOrderDeskLine(int Index, Guid ProductId, string Name, string? Photo, string Price, decimal Amount, int Quantity, string Stock, bool IsShort);

public sealed record StoreOrderDetails(StoreOrderRow Row, string? Mobile, string Poster, string HoldUntil, IReadOnlyList<StoreOrderDeskLine> Lines);

/// <param name="IsCounter">This device gets the branch's orders.</param>
public sealed record StoreOrderDeskState(bool IsCounter, string? PausedUntil, IReadOnlyList<StoreOrderRow> New, IReadOnlyList<StoreOrderRow> Held);

/// <summary>Tells the screens and the connection to the server that something about QR orders changed.</summary>
public sealed class StoreOrderSignal
{
    /// <summary>An order came, or one changed.</summary>
    public event EventHandler? OrdersChanged;

    /// <summary>What orders hold changed, so the server has to know.</summary>
    public event EventHandler? HoldsChanged;

    /// <summary>The server's settings came, or the cashier paused the orders.</summary>
    public event EventHandler? SettingsChanged;

    internal void RaiseOrders() => OrdersChanged?.Invoke(this, EventArgs.Empty);

    internal void RaiseHolds()
    {
        HoldsChanged?.Invoke(this, EventArgs.Empty);
        RaiseOrders();
    }

    internal void RaiseSettings() => SettingsChanged?.Invoke(this, EventArgs.Empty);
}
