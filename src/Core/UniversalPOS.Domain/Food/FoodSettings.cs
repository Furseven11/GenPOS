using UniversalPOS.Domain.Common;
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

/// <summary>
/// Food service settings (business_settings key "food", Sprint 08e): the carinderia/restaurant screens, the default
/// order type, the take-out container charge and the add-on groups (rice, sauces, set-meal choices). Versioned
/// configuration, never constants in code.
/// </summary>
/// <param name="Enabled">Shows the food screens (order type, Menu chip, add-ons, Today's menu).</param>
/// <param name="ContainerProductId">Product added once to a take-out sale (the "lalagyan"/packaging charge); null = none.</param>
/// <param name="KitchenTickets">Open orders print kitchen tickets ("Send to kitchen"); off by default (Step 2).</param>
/// <param name="Stations">Kitchen stations; items not in any station's categories go to the first station, or to
/// "Kitchen" when there are none.</param>
public sealed record FoodSettings(
    bool Enabled,
    OrderType DefaultOrderType,
    Guid? ContainerProductId,
    IReadOnlyList<AddOnGroup> AddOnGroups,
    bool KitchenTickets = false,
    IReadOnlyList<KitchenStation>? Stations = null)
{
    public const string DefaultStationName = "Kitchen";

    public IReadOnlyList<KitchenStation> StationList => Stations ?? [];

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

        if (StationList.Select(st => st.Id).Distinct().Count() != StationList.Count
            || StationList.Select(st => st.Name.Trim().ToUpperInvariant()).Distinct().Count() != StationList.Count)
        {
            throw new DomainException("Each kitchen station needs its own name.");
        }
    }
}
