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

/// <param name="Minutes">How long the order waits for payment.</param>
public sealed record SelfOrderReceived(string Code, decimal Total, int Minutes);

// ---- The till ----
/// <summary>An order on the "Waiting to pay" list.</summary>
public sealed record SelfOrderRow(Guid Id, string Code, string? Name, OrderType OrderType, string SourceName, int ItemCount, decimal Total,
    DateTimeOffset PlacedAt, int Minutes);

/// <param name="Key">The kiosk's key, 256 random bits as hex: both sides encrypt with it and never send it. It lies in the encrypted database.</param>
public sealed record PairedKiosk(Guid Id, string Name, string Key, DateTimeOffset PairedAt);

/// <summary>The menu on customers' phones (docs/SPRINT-19.md, step 2).</summary>
/// <param name="Token">The secret part of the QR code's address. A new one makes every printed code useless.</param>
/// <param name="Address">The till's address when the QR code was last printed.</param>
/// <param name="Online">The QR code opens the menu through the server, so a phone needs any internet instead of the store's Wi-Fi.</param>
/// <param name="WifiName">The Wi-Fi customers join; empty when the poster should not help with that.</param>
public sealed record PhoneMenuSettings(bool Enabled, string Token, string? Address = null, string? WifiName = null, string? WifiPassword = null,
    bool Online = false);

/// <summary>Self-ordering on this till (app setting, per device).</summary>
/// <param name="Enabled">Kiosks may order.</param>
/// <param name="UnpaidMinutes">An order nobody paid for leaves the list after this long.</param>
/// <param name="PausedUntil">Kiosks take no orders until then.</param>
public sealed record SelfOrderTillSettings(bool Enabled, IReadOnlyList<PairedKiosk> Kiosks, int UnpaidMinutes = SelfOrderTillSettings.DefaultUnpaidMinutes,
    DateTimeOffset? PausedUntil = null, PhoneMenuSettings? Phones = null)
{
    public const int DefaultUnpaidMinutes = 15;
    public const int MinUnpaidMinutes = 5;
    public const int MaxUnpaidMinutes = 120;

    public static SelfOrderTillSettings Default { get; } = new(false, []);

    public bool PhonesEnabled => Phones is { Enabled: true };

    /// <summary>The till takes orders customers make themselves, in at least one way.</summary>
    public bool AnyEnabled => Enabled || PhonesEnabled;

    internal bool IsEnabled(SelfOrderSource? source) => source switch { SelfOrderSource.Kiosk => Enabled, SelfOrderSource.Phone => PhonesEnabled, _ => AnyEnabled };

    internal int Minutes => Math.Clamp(UnpaidMinutes, MinUnpaidMinutes, MaxUnpaidMinutes);

    /// <summary>Orders placed at this time or before have waited too long.</summary>
    internal DateTimeOffset UnpaidSince(DateTimeOffset now) => now - TimeSpan.FromMinutes(Minutes);

    /// <summary>The end of the pause, while there is one. A date further away than a pause can last comes from a changed clock.</summary>
    public DateTimeOffset? PauseEnd(DateTimeOffset now) => PausedUntil is { } until && until > now && until <= now + SelfOrderDesk.PauseTime ? until : null;
}

/// <param name="Code">Twelve letters and digits, typed on the kiosk.</param>
public sealed record PairingCode(string Code, DateTimeOffset ExpiresAt);

/// <param name="Key">This kiosk's key, given once.</param>
public sealed record PairKioskResult(Guid KioskId, string Key, string StoreName);

/// <summary>A device in the store's network was blocked: it tried again and again without being a paired kiosk.</summary>
public sealed record SelfOrderAttack(string Address, DateTimeOffset At);

/// <summary>Raised when the list or the settings of self-ordering change on this device, from any thread.</summary>
public sealed class SelfOrderSignal
{
    public event EventHandler? OrdersChanged;

    public event EventHandler? SettingsChanged;

    public event EventHandler? Attacked;

    /// <summary>The last blocked device since the app started.</summary>
    public SelfOrderAttack? LastAttack { get; private set; }

    internal void RaiseOrders() => OrdersChanged?.Invoke(this, EventArgs.Empty);

    internal void RaiseSettings() => SettingsChanged?.Invoke(this, EventArgs.Empty);

    internal void RaiseAttack(SelfOrderAttack attack)
    {
        LastAttack = attack;
        Attacked?.Invoke(this, EventArgs.Empty);
    }
}
