using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Domain.Food;

/// <summary>
/// One choice in an add-on group. With a <see cref="ProductId"/> the choice becomes its own sale line (stock, VAT and
/// SC/PWD follow that product): <see cref="Price"/> null = the product's own price, 0 = included (set meals), more =
/// that price. Without a product it is a free note on the item ("Spicy", "Walang sibuyas") and must have no price.
/// </summary>
public sealed record AddOnOption(string Name, Guid? ProductId = null, decimal? Price = null)
{
    public const int NameMaxLength = 40;

    public bool IsNote => ProductId is null;
}

/// <summary>
/// A group of add-ons offered when a menu item is tapped, e.g. "Rice" (Plain, Half, Garlic) or "Drink" in a set meal.
/// Applies to the listed menu items and to every item in the listed categories (sub-categories included by the caller).
/// </summary>
/// <param name="MinChoices">0 = optional; 1 or more = the cashier must pick at least that many.</param>
/// <param name="MaxChoices">Most choices that can be picked (1 = pick one).</param>
public sealed record AddOnGroup(
    Guid Id,
    string Name,
    int MinChoices,
    int MaxChoices,
    IReadOnlyList<AddOnOption> Options,
    IReadOnlyList<Guid> ProductIds,
    IReadOnlyList<Guid> CategoryIds)
{
    public const int NameMaxLength = 40;
    public const int MaxOptions = 30;

    public bool AppliesTo(Guid productId, IReadOnlyCollection<Guid> categoryIds) =>
        ProductIds.Contains(productId) || CategoryIds.Any(categoryIds.Contains);

    public void Validate()
    {
        Guard.NotEmpty(Id, "Add-on group");
        Guard.Required(Name, "Add-on group name", NameMaxLength);
        if (Options.Count is 0 or > MaxOptions)
        {
            throw new DomainException($"{Name}: give 1 to {MaxOptions} choices.");
        }

        if (MinChoices < 0 || MaxChoices < 1 || MinChoices > MaxChoices || MaxChoices > Options.Count)
        {
            throw new DomainException($"{Name}: pick-at-least must be 0 or more, pick-at-most 1 to {Options.Count}, and at least ≤ at most.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in Options)
        {
            var name = Guard.Required(o.Name, $"{Name}: choice name", AddOnOption.NameMaxLength);
            if (!names.Add(name))
            {
                throw new DomainException($"{Name}: \"{name}\" is listed twice.");
            }

            if (o.ProductId == Guid.Empty)
            {
                throw new DomainException($"{Name}: \"{name}\" has no product.");
            }

            if (o.Price is { } p && (p < 0 || p != decimal.Round(p, 2)))
            {
                throw new DomainException($"{Name}: \"{name}\" needs a price of ₱0 or more, in centavos.");
            }

            if (o.IsNote && o.Price is > 0)
            {
                throw new DomainException($"{Name}: \"{name}\" has a price, so choose the product it sells.");
            }
        }

        if (ProductIds.Count == 0 && CategoryIds.Count == 0)
        {
            throw new DomainException($"{Name}: choose the menu items or categories it is offered with.");
        }
    }
}

/// <summary>
/// A kitchen station (Sprint 08e Step 2): Kitchen, Grill, Drinks/Bar. Items in the listed categories (sub-categories
/// included by the caller) print on this station's kitchen ticket. Which printer a station uses is a device setting.
/// </summary>
public sealed record KitchenStation(Guid Id, string Name, IReadOnlyList<Guid> CategoryIds)
{
    public const int NameMaxLength = 40;
    public const int MaxStations = 10;

    public void Validate()
    {
        Guard.NotEmpty(Id, "Kitchen station");
        Guard.Required(Name, "Station name", NameMaxLength);
    }
}

/// <summary>A delivery channel's own price for a menu item (Sprint 08e Step 4), for one of the item's base unit.</summary>
public sealed record ChannelPrice(Guid ProductId, decimal Price);

/// <summary>
/// A delivery channel (Sprint 08e Step 4): GrabFood, foodpanda, own rider, Facebook orders. Orders are typed in by hand;
/// there is no connection to the apps. Prices on the channel are its own price list: an item's own price when one is
/// listed, otherwise the store price plus <see cref="MarkupPercent"/>, rounded up to <see cref="RoundTo"/>.
/// </summary>
/// <param name="CommissionPercent">What the app keeps of each order's total (for the commissions report; not on the bill).</param>
/// <param name="MarkupPercent">Added to store prices for items with no price of their own (0 = store prices).</param>
/// <param name="RoundTo">Marked-up prices are rounded up to this many pesos (0 = to the centavo; e.g. 1 or 5).</param>
/// <param name="PaymentMethodCode">The payment method the till picks for the channel (e.g. the app pays the store); null = ask.</param>
/// <param name="Prices">Items with their own price on this channel, for the item's base unit.</param>
public sealed record DeliveryChannel(
    Guid Id,
    string Name,
    decimal CommissionPercent = 0,
    decimal MarkupPercent = 0,
    decimal RoundTo = 0,
    string? PaymentMethodCode = null,
    IReadOnlyList<ChannelPrice>? Prices = null,
    bool Active = true)
{
    public const int NameMaxLength = 40;
    public const int MaxChannels = 10;
    public const int MaxPrices = 500;
    public const decimal MaxCommissionPercent = 60m;
    public const decimal MaxMarkupPercent = 100m;
    public const decimal MaxRoundTo = 100m;

    public IReadOnlyList<ChannelPrice> PriceList => Prices ?? [];

    /// <summary>The channel price of a line priced <paramref name="storePrice"/> at the store; Changed = false when it is the store price.</summary>
    public (Money Price, bool Changed) PriceFor(Guid productId, bool baseUnit, Money storePrice)
    {
        if (baseUnit && PriceList.FirstOrDefault(p => p.ProductId == productId) is { } own)
        {
            return (new Money(own.Price), own.Price != storePrice.Amount);
        }

        if (MarkupPercent <= 0)
        {
            return (storePrice, false);
        }

        var raised = storePrice.Amount * (1 + MarkupPercent / 100m);
        var rounded = RoundTo > 0 ? Math.Ceiling(raised / RoundTo) * RoundTo : Math.Ceiling(raised * 100m) / 100m;
        return (new Money(rounded), rounded != storePrice.Amount);
    }

    public void Validate()
    {
        Guard.NotEmpty(Id, "Delivery channel");
        var name = Guard.Required(Name, "Channel name", NameMaxLength);
        static bool Centavos(decimal d) => d == decimal.Round(d, 2);
        if (CommissionPercent < 0 || CommissionPercent > MaxCommissionPercent || !Centavos(CommissionPercent))
        {
            throw new DomainException($"{name}: the commission is 0 to {MaxCommissionPercent:0} %, at most 2 decimals.");
        }

        if (MarkupPercent < 0 || MarkupPercent > MaxMarkupPercent || !Centavos(MarkupPercent))
        {
            throw new DomainException($"{name}: the price markup is 0 to {MaxMarkupPercent:0} %, at most 2 decimals.");
        }

        if (RoundTo < 0 || RoundTo > MaxRoundTo || !Centavos(RoundTo))
        {
            throw new DomainException($"{name}: round prices to 0 (centavos) up to ₱{MaxRoundTo:0}.");
        }

        if (PaymentMethodCode is { } code && (string.IsNullOrWhiteSpace(code) || code.Length > 20))
        {
            throw new DomainException($"{name}: choose the payment method or none.");
        }

        if (PriceList.Count > MaxPrices)
        {
            throw new DomainException($"{name}: at most {MaxPrices} item prices.");
        }

        if (PriceList.Any(p => p.ProductId == Guid.Empty || p.Price < 0 || !Centavos(p.Price)))
        {
            throw new DomainException($"{name}: each item price is ₱0 or more, in centavos.");
        }

        if (PriceList.Select(p => p.ProductId).Distinct().Count() != PriceList.Count)
        {
            throw new DomainException($"{name}: an item has two prices.");
        }
    }
}

/// <summary>
/// Food service settings (business_settings key "food", Sprint 08e): the carinderia/restaurant screens, the default
/// order type, the take-out container charge and the add-on groups (rice, sauces, set-meal choices). Versioned
/// configuration, never constants in code.
/// </summary>
/// <param name="Enabled">Shows the food screens (order type, Menu chip, add-ons, Today's menu).</param>
/// <param name="ContainerProductId">Product added once to a take-out or delivery sale (the "lalagyan"/packaging charge); null = none.</param>
/// <param name="KitchenTickets">Open orders print kitchen tickets ("Send to kitchen"); off by default (Step 2).</param>
/// <param name="Stations">Kitchen stations; items not in any station's categories go to the first station, or to
/// "Kitchen" when there are none.</param>
/// <param name="ServiceChargePercent">Service charge (Step 3): 0 = off (the default); the owner sets the percent.</param>
/// <param name="ServiceChargeOrderTypes">Order types that pay it; null = dine-in only.</param>
/// <param name="ServiceChargeAfterSpecial">Work it out on the amount after the SC/PWD discount (default: before).</param>
/// <param name="ServiceChargeProductId">The built-in "Service charge" product (SKU SVCCHG), created when it is switched on.
/// Its tax category on the product screen is the service charge's VAT treatment.</param>
/// <param name="Tips">Cash tips taken at payment, kept in the drawer as a non-sale line (Step 3); off by default.</param>
/// <param name="TakeOutItemsPerBeneficiary">Take-out and delivery SC/PWD: the beneficiaries' items must be ticked, at most
/// this many per person (a single-serving meal: viand, rice, drink). 0 = no limit.</param>
/// <param name="DefaultGroupSplit">How a dine-in group shares the SC/PWD discount when more than one person eats.</param>
/// <param name="Channels">Delivery channels (Step 4), shown when the order type is Delivery.</param>
public sealed record FoodSettings(
    bool Enabled,
    OrderType DefaultOrderType,
    Guid? ContainerProductId,
    IReadOnlyList<AddOnGroup> AddOnGroups,
    bool KitchenTickets = false,
    IReadOnlyList<KitchenStation>? Stations = null,
    decimal ServiceChargePercent = 0,
    IReadOnlyList<OrderType>? ServiceChargeOrderTypes = null,
    bool ServiceChargeAfterSpecial = false,
    Guid? ServiceChargeProductId = null,
    bool Tips = false,
    int TakeOutItemsPerBeneficiary = 3,
    GroupSplit DefaultGroupSplit = GroupSplit.ProRata,
    IReadOnlyList<DeliveryChannel>? Channels = null)
{
    public IReadOnlyList<DeliveryChannel> ChannelList => Channels ?? [];

    public const string DefaultStationName = "Kitchen";

    public const decimal MaxServiceChargePercent = 20m;

    public IReadOnlyList<KitchenStation> StationList => Stations ?? [];

    public IReadOnlyList<OrderType> ServiceChargeTypes => ServiceChargeOrderTypes ?? [OrderType.DineIn];

    public bool ServiceChargeOn => Enabled && ServiceChargePercent > 0;

    /// <summary>True when an order of this type pays the service charge.</summary>
    public bool ServiceChargeApplies(OrderType orderType) =>
        ServiceChargeOn && ServiceChargeProductId is not null && orderType != OrderType.None && ServiceChargeTypes.Contains(orderType);

    public const int MaxGroups = 50;

    public static FoodSettings Default { get; } = new(false, OrderType.DineIn, null, []);

    public IEnumerable<AddOnGroup> GroupsFor(Guid productId, IReadOnlyCollection<Guid> categoryIds) =>
        AddOnGroups.Where(g => g.AppliesTo(productId, categoryIds));

    public void Validate()
    {
        if (DefaultOrderType is not (OrderType.DineIn or OrderType.TakeOut))
        {
            throw new DomainException("The default order type is dine-in or take-out.");
        }

        if (ContainerProductId == Guid.Empty)
        {
            throw new DomainException("Choose the container product or none.");
        }

        if (AddOnGroups.Count > MaxGroups)
        {
            throw new DomainException($"At most {MaxGroups} add-on groups.");
        }

        if (AddOnGroups.Select(g => g.Id).Distinct().Count() != AddOnGroups.Count)
        {
            throw new DomainException("Each add-on group needs its own ID.");
        }

        foreach (var g in AddOnGroups)
        {
            g.Validate();
        }

        if (StationList.Count > KitchenStation.MaxStations)
        {
            throw new DomainException($"At most {KitchenStation.MaxStations} kitchen stations.");
        }

        foreach (var st in StationList)
        {
            st.Validate();
        }

        if (ServiceChargePercent < 0 || ServiceChargePercent > MaxServiceChargePercent || ServiceChargePercent != decimal.Round(ServiceChargePercent, 2))
        {
            throw new DomainException($"The service charge is 0 to {MaxServiceChargePercent:0} %, at most 2 decimals.");
        }

        if (ServiceChargeTypes.Any(t => t is not (OrderType.DineIn or OrderType.TakeOut or OrderType.Delivery)) || ServiceChargeTypes.Count == 0
            || ServiceChargeTypes.Distinct().Count() != ServiceChargeTypes.Count)
        {
            throw new DomainException("Choose the order types that pay the service charge.");
        }

        if (ServiceChargeProductId == Guid.Empty)
        {
            throw new DomainException("The service charge product is missing.");
        }

        if (TakeOutItemsPerBeneficiary is < 0 or > 20)
        {
            throw new DomainException("Take-out SC/PWD items per person are 0 (no limit) to 20.");
        }

        if (DefaultGroupSplit is not (GroupSplit.ProRata or GroupSplit.PickItems))
        {
            throw new DomainException("A group shares the SC/PWD discount pro-rata or by picked items.");
        }

        if (ChannelList.Count > DeliveryChannel.MaxChannels)
        {
            throw new DomainException($"At most {DeliveryChannel.MaxChannels} delivery channels.");
        }

        foreach (var c in ChannelList)
        {
            c.Validate();
        }

        if (ChannelList.Select(c => c.Id).Distinct().Count() != ChannelList.Count
            || ChannelList.Select(c => c.Name.Trim().ToUpperInvariant()).Distinct().Count() != ChannelList.Count)
        {
            throw new DomainException("Each delivery channel needs its own name.");
        }

        if (StationList.Select(st => st.Id).Distinct().Count() != StationList.Count
            || StationList.Select(st => st.Name.Trim().ToUpperInvariant()).Distinct().Count() != StationList.Count)
        {
            throw new DomainException("Each kitchen station needs its own name.");
        }
    }
}
