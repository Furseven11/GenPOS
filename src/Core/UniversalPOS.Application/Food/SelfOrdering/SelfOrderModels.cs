using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Food.SelfOrdering;

/// <summary>Why a customer's request was not taken; the page shows the message that fits.</summary>
public enum SelfOrderRefusal
{
    /// <summary>Self-ordering is off, or this till can't sell now.</summary>
    Closed = 0,

    /// <summary>A price, item or choice is not what the customer saw: show the new menu.</summary>
    Changed = 1,

    /// <summary>Too many unpaid orders are waiting.</summary>
    Busy = 2,
}

/// <summary>A customer's request was not taken. The message is safe to show to a customer.</summary>
public sealed class SelfOrderRefusedException : Exception
{
    public SelfOrderRefusedException(SelfOrderRefusal reason, string message, Exception? innerException = null) : base(message, innerException) =>
        Reason = reason;

    public SelfOrderRefusal Reason { get; }
}

// ---- What the customer's screen gets ----
/// <param name="Amount">What the choice adds to one item; for a size it is the item's full price.</param>
/// <param name="Price">The price written on the button; null when nothing should be written.</param>
/// <param name="Sections">The rows this choice brings along: the side and drink of a meal.</param>
public sealed record CustomerOption(string Key, string Name, decimal? Price, decimal Amount, bool SoldOut, IReadOnlyList<CustomerSection> Sections);

/// <param name="Kind">"size", "meal", "part" or "extras".</param>
public sealed record CustomerSection(string Key, string Kind, string Name, int Min, int Max, IReadOnlyList<CustomerOption> Options);

/// <param name="Price">The price of the item, or its lowest size.</param>
/// <param name="Photo">File name of the photo, for <c>photo/{name}</c>.</param>
public sealed record CustomerItem(Guid Id, string Name, decimal Price, string? Photo, bool SoldOut, IReadOnlyList<CustomerSection> Sections);

public sealed record CustomerCategory(Guid Id, string Name, IReadOnlyList<CustomerItem> Items);

public sealed record CustomerMenu(string StoreName, IReadOnlyList<CustomerCategory> Categories);

// ---- What the customer's screen sends ----
public sealed record SelfOrderPick(string? Section, string? Option);

public sealed record SelfOrderLine(Guid ItemId, int Quantity, IReadOnlyList<SelfOrderPick>? Picks);

/// <param name="RequestId">Made once per order by the customer's device: sending it again gives the same number.</param>
/// <param name="OrderType">"DineIn" or "TakeOut".</param>
/// <param name="Total">The total the customer saw; an order with another total is not taken.</param>
public sealed record SelfOrderRequest(Guid RequestId, string? OrderType, string? Name, decimal Total, IReadOnlyList<SelfOrderLine>? Lines);

public sealed record SelfOrderReceived(string Code, decimal Total);

// ---- The till ----
/// <summary>An order on the "Waiting to pay" list.</summary>
public sealed record SelfOrderRow(Guid Id, string Code, string? Name, OrderType OrderType, string SourceName, int ItemCount, decimal Total,
    DateTimeOffset PlacedAt, int Minutes);

/// <param name="KeyHash">SHA-256 of the kiosk's key. The key itself is only on the kiosk.</param>
public sealed record PairedKiosk(Guid Id, string Name, string KeyHash, DateTimeOffset PairedAt);

/// <summary>Self-ordering on this till (app setting, per device).</summary>
public sealed record SelfOrderTillSettings(bool Enabled, IReadOnlyList<PairedKiosk> Kiosks)
{
    public static SelfOrderTillSettings Default { get; } = new(false, []);
}

/// <param name="Code">Six digits, typed on the kiosk.</param>
public sealed record PairingCode(string Code, DateTimeOffset ExpiresAt);

public sealed record PairKioskResult(string Key, string StoreName);

/// <summary>Raised when the list or the settings of self-ordering change on this device, from any thread.</summary>
public sealed class SelfOrderSignal
{
    public event EventHandler? OrdersChanged;

    public event EventHandler? SettingsChanged;

    internal void RaiseOrders() => OrdersChanged?.Invoke(this, EventArgs.Empty);

    internal void RaiseSettings() => SettingsChanged?.Invoke(this, EventArgs.Empty);
}
