using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Food;

/// <summary>One category of the menu board with its items, both in the owner's order. Nothing re-sorts them.</summary>
public sealed record FastCategory(Guid Id, string Name, IReadOnlyList<Guid> ProductIds)
{
    public const int NameMaxLength = 30;
    public const int MaxItems = 60;

    public void Validate()
    {
        Guard.NotEmpty(Id, "Menu board category");
        var name = Guard.Required(Name, "Category name", NameMaxLength);
        if (ProductIds.Count > MaxItems)
        {
            throw new DomainException($"{name}: at most {MaxItems} items in one category.");
        }

        if (ProductIds.Contains(Guid.Empty) || ProductIds.Distinct().Count() != ProductIds.Count)
        {
            throw new DomainException($"{name}: an item is listed twice.");
        }
    }
}

/// <summary>One choice of a meal part, e.g. "Regular fries" at ₱35 inside the meal, and its larger version for the large meal.</summary>
/// <param name="UnitId">The size sold in the meal (the item's base unit when it has no sizes).</param>
/// <param name="Price">Its price inside the meal (VAT-inclusive, like every price).</param>
/// <param name="LargeUnitId">The size sold in the large meal; null = the same as in the normal meal.</param>
public sealed record MealChoice(Guid ProductId, Guid UnitId, decimal Price, Guid? LargeUnitId = null, decimal? LargePrice = null)
{
    public (Guid UnitId, decimal Price) For(bool large) => large && LargeUnitId is { } u ? (u, LargePrice ?? Price) : (UnitId, Price);

    internal void Validate(string part)
    {
        Guard.NotEmpty(ProductId, $"{part}: item");
        Guard.NotEmpty(UnitId, $"{part}: size");
        if (LargeUnitId == Guid.Empty || LargeUnitId is null != LargePrice is null)
        {
            throw new DomainException($"{part}: give the large size and its price, or neither.");
        }

        if (!Centavos(Price) || (LargePrice is { } l && !Centavos(l)))
        {
            throw new DomainException($"{part}: a price is ₱0 or more, in centavos.");
        }
    }

    private static bool Centavos(decimal d) => d >= 0 && d == decimal.Round(d, 2);
}

/// <summary>A part of a meal ("Side", "Drink"): exactly one choice is picked; the first one is picked by itself.</summary>
public sealed record MealPart(Guid Id, string Name, IReadOnlyList<MealChoice> Choices)
{
    public const int NameMaxLength = 30;
    public const int MaxChoices = 20;

    internal void Validate(string meal)
    {
        Guard.NotEmpty(Id, "Meal part");
        var name = Guard.Required(Name, $"{meal}: part name", NameMaxLength);
        if (Choices.Count is 0 or > MaxChoices)
        {
            throw new DomainException($"{meal}, {name}: give 1 to {MaxChoices} choices.");
        }

        foreach (var c in Choices)
        {
            c.Validate($"{meal}, {name}");
        }

        if (Choices.Select(c => c.ProductId).Distinct().Count() != Choices.Count)
        {
            throw new DomainException($"{meal}, {name}: an item is listed twice.");
        }
    }
}

/// <summary>
/// "Make it a meal": the item keeps its own price and the parts (side, drink) are added at their price inside the meal, so
/// each part keeps its own product, VAT, stock and recipe. Offered with the listed items and every item of the listed categories.
/// </summary>
public sealed record MealOffer(Guid Id, string Name, IReadOnlyList<Guid> ProductIds, IReadOnlyList<Guid> CategoryIds, IReadOnlyList<MealPart> Parts)
{
    public const int NameMaxLength = 30;
    public const int MaxParts = 5;

    /// <summary>True when at least one choice has a large version, so the large meal is offered.</summary>
    public bool HasLarge => Parts.Any(p => p.Choices.Any(c => c.LargeUnitId is not null));

    public bool AppliesTo(Guid productId, IReadOnlyCollection<Guid> categoryIds) =>
        ProductIds.Contains(productId) || CategoryIds.Any(categoryIds.Contains);

    /// <summary>The name on the receipt and in the reports.</summary>
    public string NameFor(bool large) => large ? $"{Name} (Large)" : Name;

    public void Validate()
    {
        Guard.NotEmpty(Id, "Meal");
        var name = Guard.Required(Name, "Meal name", NameMaxLength);
        if (Parts.Count is 0 or > MaxParts)
        {
            throw new DomainException($"{name}: a meal has 1 to {MaxParts} parts, for example Side and Drink.");
        }

        foreach (var p in Parts)
        {
            p.Validate(name);
        }

        if (Parts.Select(p => p.Id).Distinct().Count() != Parts.Count
            || Parts.Select(p => p.Name.Trim().ToUpperInvariant()).Distinct().Count() != Parts.Count)
        {
            throw new DomainException($"{name}: each part needs its own name.");
        }

        if (ProductIds.Count == 0 && CategoryIds.Count == 0)
        {
            throw new DomainException($"{name}: choose the items or categories it is offered with.");
        }
    }
}

/// <summary>
/// Fast food and café settings (business setting <c>fastfood</c>, docs/SPRINT-12.md §2-4): the menu board, the meals, when an
/// order is late and whether the kitchen ticket prints by itself.
/// </summary>
public sealed record FastFoodSettings(
    IReadOnlyList<FastCategory>? Board = null,
    IReadOnlyList<MealOffer>? Meals = null,
    int LateMinutes = FastFoodSettings.DefaultLateMinutes,
    bool PrintKitchenTickets = true)
{
    public const string Key = "fastfood";
    public const int DefaultLateMinutes = 10;
    public const int MaxLateMinutes = 180;
    public const int MaxCategories = 20;
    public const int MaxMeals = 30;

    public static FastFoodSettings Default { get; } = new();

    public IReadOnlyList<FastCategory> BoardList => Board ?? [];

    public IReadOnlyList<MealOffer> MealList => Meals ?? [];

    /// <summary>True once the owner arranged the board; until then the screen shows the menu items by product category.</summary>
    public bool IsArranged => BoardList.Any(c => c.ProductIds.Count > 0);

    public IEnumerable<MealOffer> MealsFor(Guid productId, IReadOnlyCollection<Guid> categoryIds) =>
        MealList.Where(m => m.AppliesTo(productId, categoryIds));

    public void Validate()
    {
        if (BoardList.Count > MaxCategories)
        {
            throw new DomainException($"At most {MaxCategories} categories on the menu board.");
        }

        foreach (var c in BoardList)
        {
            c.Validate();
        }

        Unique(BoardList.Select(c => (c.Id, c.Name)), "menu board category");
        if (MealList.Count > MaxMeals)
        {
            throw new DomainException($"At most {MaxMeals} meals.");
        }

        foreach (var m in MealList)
        {
            m.Validate();
        }

        Unique(MealList.Select(m => (m.Id, m.Name)), "meal");
        if (LateMinutes is < 1 or > MaxLateMinutes)
        {
            throw new DomainException($"An order is late after 1 to {MaxLateMinutes} minutes.");
        }
    }

    private static void Unique(IEnumerable<(Guid Id, string Name)> items, string what)
    {
        var list = items.ToList();
        if (list.Select(i => i.Id).Distinct().Count() != list.Count
            || list.Select(i => i.Name.Trim().ToUpperInvariant()).Distinct().Count() != list.Count)
        {
            throw new DomainException($"Each {what} needs its own name.");
        }
    }
}
