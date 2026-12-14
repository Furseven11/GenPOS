using UniversalPOS.Domain.Food;

namespace UniversalPOS.Application.Food;

public static class FoodEvents
{
    public const string SettingsUpdated = "food.settings.updated";
    public const string AvailabilitySet = "food.menu_availability.set";
}

/// <summary>One choice of an add-on group as the till shows it.</summary>
/// <param name="ProductId">The product the choice sells; null for a free note choice ("Spicy").</param>
/// <param name="Price">What the choice adds to the bill (0 when included).</param>
/// <param name="Unavailable">The product is inactive, has no price or is sold out today.</param>
public sealed record AddOnChoiceView(string Name, Guid? ProductId, Guid? UnitId, decimal Price, bool Unavailable);

public sealed record AddOnGroupView(Guid Id, string Name, int MinChoices, int MaxChoices, IReadOnlyList<AddOnChoiceView> Choices);

/// <summary>A menu item on the Today's menu screen.</summary>
public sealed record MenuItemRow(Guid ProductId, string Sku, string Name, string? CategoryName, decimal? Price, string UnitCode, bool Available);

public sealed record SaveFoodSettingsCommand(FoodSettings Settings, Guid? ApprovalId = null);

public sealed record SetMenuAvailabilityCommand(IReadOnlyList<Guid> ProductIds, bool Available, Guid? ApprovalId = null);

/// <summary>A product named in the food settings, for the settings screen.</summary>
public sealed record FoodProductRef(Guid Id, string Sku, string Name);
