using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Food;

namespace UniversalPOS.Application.Food;

/// <summary>One category of the menu board with its tiles, in the owner's order.</summary>
public sealed record BoardCategoryView(Guid Id, string Name, IReadOnlyList<TillTile> Tiles);

/// <param name="IsArranged">False until the owner arranged the board: it then shows the menu items by product category.</param>
public sealed record FastBoardView(bool IsArranged, IReadOnlyList<BoardCategoryView> Categories);

public sealed record SizeChoiceView(Guid UnitId, string Name, decimal? Price);

/// <summary>A choice of a meal part, with its size and price in the normal and in the large meal.</summary>
public sealed record MealChoiceView(Guid ProductId, string Name, Guid UnitId, decimal Price, Guid LargeUnitId, string LargeName, decimal LargePrice,
    bool Unavailable);

public sealed record MealPartView(Guid Id, string Name, IReadOnlyList<MealChoiceView> Choices);

/// <param name="Price">What the meal adds to the item with the first available choice of every part.</param>
/// <param name="LargePrice">The same for the large meal; null when there is none.</param>
public sealed record MealView(Guid Id, string Name, decimal Price, decimal? LargePrice, IReadOnlyList<MealPartView> Parts);

/// <summary>Everything the choices panel offers for one item: sizes, meals, and the add-on groups (changes and extras).</summary>
public sealed record ItemChoicesView(Guid ProductId, string Name, Guid BaseUnitId, decimal? BasePrice, IReadOnlyList<SizeChoiceView> Sizes,
    IReadOnlyList<MealView> Meals, IReadOnlyList<AddOnGroupView> Groups)
{
    public bool HasChoices => Sizes.Count > 0 || Meals.Count > 0 || Groups.Count > 0;
}

public sealed record SaveFastFoodCommand(FastFoodSettings Settings, Guid? ApprovalId = null);

/// <summary>A size of an item: the name the owner uses ("Medium", "16oz") and its price.</summary>
public sealed record SizeInput(string Name, decimal Price);

/// <summary>Sets the sizes of a menu item. Sizes that are left out stop being sold; no sizes = one price again.</summary>
public sealed record SaveSizesCommand(Guid ProductId, IReadOnlyList<SizeInput> Sizes, Guid? ApprovalId = null,
    Domain.Catalog.BusinessArea Service = Domain.Catalog.BusinessArea.FastFood);

/// <summary>A product with the units a meal part can sell it in, for the meals screen.</summary>
public sealed record MealItemView(Guid ProductId, string Name, IReadOnlyList<SizeChoiceView> Units);

/// <summary>A menu item (or one of its sizes) on the recipes screen.</summary>
/// <param name="Cost">Ingredients of one serving at average cost; null when the user may not see costs or there is no recipe.</param>
public sealed record RecipeRow(Guid ProductId, Guid UnitId, string Name, string? SizeName, bool HasOwnRecipe, int Ingredients, decimal? Price, decimal? Cost)
{
    /// <summary>Price without VAT is not known here, so the percentage is of the menu price.</summary>
    public decimal? CostPercent => Cost is { } c && Price is > 0 and { } p ? decimal.Round(c * 100m / p, 1) : null;
}

/// <param name="Units">The units the amount can be given in: the ingredient's own, plus G for KG and ML for L.</param>
public sealed record IngredientView(Guid ProductId, string Name, Guid UnitId, decimal Quantity, IReadOnlyList<IngredientUnit> Units, decimal? Cost);

public sealed record IngredientUnit(Guid UnitId, string Code, decimal InBase);

public sealed record RecipeView(Guid ProductId, Guid UnitId, string Title, IReadOnlyList<IngredientView> Ingredients, string? FallbackNote)
{
    /// <summary>The food services that sell the item.</summary>
    public Domain.Catalog.BusinessArea Areas { get; init; }
}

public sealed record RecipeLineInput(Guid ProductId, Guid UnitId, decimal Quantity);

public sealed record SaveRecipeCommand(Guid ProductId, Guid UnitId, IReadOnlyList<RecipeLineInput> Lines, Guid? ApprovalId = null);
