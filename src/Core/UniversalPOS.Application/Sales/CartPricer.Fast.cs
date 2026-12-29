using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>Fast food and café parts of the pricing (docs/SPRINT-12.md §2, 3 and 5): meals, and the ingredients recipes use.</summary>
public sealed partial class CartPricer
{
    internal async Task<FastFoodSettings> FastSettingsAsync(Guid tenantId, CancellationToken ct) =>
        await businessSettings.GetAsync<FastFoodSettings>(tenantId, FastFoodSettings.Key, ct) ?? FastFoodSettings.Default;

    private static void CheckFast(CartInput cart)
    {
        if (cart.FastFood && cart.OrderType == OrderType.None)
        {
            throw new ValidationException("Choose dine-in, take-out or delivery.");
        }

        if (cart.FastFood && cart.Lines.Any(l => l.OrderLineId is not null))
        {
            throw new ValidationException("A Carinderia order is paid on the Carinderia screen.");
        }

        if (!cart.FastFood && cart.Lines.Any(l => l.MealId is not null))
        {
            throw new ValidationException("Meals are sold on the Fast food and café screen.");
        }
    }

    /// <summary>The meal of an item line, still offered with it.</summary>
    private static MealOffer Meal(CartLineInput item, AddOnContext context, string itemName) =>
        context.Fast?.MealList.FirstOrDefault(m => m.Id == item.MealId)
        ?? throw new ValidationException($"{itemName}: this meal is no longer offered. Remove the item and add it again.");

    private static MealPart? Part(CartInput cart, int index, AddOnContext? context)
    {
        var input = cart.Lines[index];
        return context is not null && input.AddOnOf is { } p && p >= 0 && p < index && cart.Lines[p].MealId is { } mealId
            ? context.Fast?.MealList.FirstOrDefault(m => m.Id == mealId)?.Parts.FirstOrDefault(x => x.Id == input.AddOnGroupId)
            : null;
    }

    private static bool IsMealPart(CartInput cart, int index, AddOnContext? context) => Part(cart, index, context) is not null;

    /// <summary>The price of a meal part inside its meal, or null when the line is not a meal part.</summary>
    private static decimal? MealPartPrice(CartInput cart, int index, Product product, UnitOfMeasure unit, AddOnContext? context)
    {
        if (Part(cart, index, context) is not { } part)
        {
            return null;
        }

        var input = cart.Lines[index];
        var parent = cart.Lines[input.AddOnOf!.Value];
        var choice = part.Choices.FirstOrDefault(c => c.ProductId == product.Id)
                     ?? throw new ValidationException($"{product.Name} is not a choice in {part.Name}.");
        var (unitId, price) = choice.For(parent.MealLarge);
        if (unitId != unit.Id)
        {
            throw new ValidationException($"{product.Name}: the meal comes with another size. Remove the item and add it again.");
        }

        if (input.Quantity != parent.Quantity)
        {
            throw new ValidationException($"{product.Name}: each meal has one {part.Name.ToLowerInvariant()}.");
        }

        return price;
    }

    /// <summary>Checks that the item's meal is complete (one choice in every part) and returns its name; null without a meal.</summary>
    private static string? MealName(CartInput cart, int index, Product product, AddOnContext? context)
    {
        var input = cart.Lines[index];
        if (input.MealId is null)
        {
            return null;
        }

        if (input.AddOnOf is not null)
        {
            throw new ValidationException($"{product.Name}: only an item can be made into a meal.");
        }

        var meal = Meal(input, context!, product.Name);
        if (!meal.AppliesTo(product.Id, CategoryChain(product.CategoryId, context!.CategoryParents)))
        {
            throw new ValidationException($"{meal.Name} is not offered with {product.Name}.");
        }

        if (input.MealLarge && !meal.HasLarge)
        {
            throw new ValidationException($"{meal.Name} has no large version.");
        }

        foreach (var part in meal.Parts)
        {
            if (cart.Lines.Count(l => l.AddOnOf == index && l.AddOnGroupId == part.Id) != 1)
            {
                throw new ValidationException($"{product.Name}: choose one {part.Name.ToLowerInvariant()} for the {meal.Name}.");
            }
        }

        return meal.NameFor(input.MealLarge);
    }

    /// <summary>
    /// What the recipes of the cart's menu items take out of the stock. It also puts the ingredients' average cost on each
    /// line, so profit reports are right. Nothing when the store doesn't use recipes.
    /// </summary>
    private async Task<IReadOnlyList<IngredientUse>> IngredientsAsync(Actor actor, CartInput cart, List<SaleLineDraft> drafts,
        IReadOnlyDictionary<Guid, Product> productMap, BusinessArea servicesOn, CancellationToken ct)
    {
        var menu = drafts.Select(d => d.ProductId).Distinct().Where(id => productMap[id].Type == ProductType.Menu).ToList();
        if (menu.Count == 0 || !(await ModulesAsync(actor.TenantId, ct)).Recipes)
        {
            return [];
        }

        var byItem = (await recipes.ListForProductsAsync(actor.TenantId, menu, ct)).ToDictionary(r => (r.ProductId, r.UnitId), r => r.Lines);
        if (byItem.Count == 0)
        {
            return [];
        }

        var ingredientIds = byItem.Values.SelectMany(l => l).Select(l => l.ProductId).Distinct().ToList();
        var ingredients = (await products.ListByIdsAsync(ingredientIds, ct)).Where(p => p.TenantId == actor.TenantId && p.Type == ProductType.Stock)
            .ToDictionary(p => p.Id);
        var places = ingredients.ToDictionary(p => p.Key, p => ServiceRules.Place(ServiceOf(cart, p.Value.Areas, servicesOn), p.Value.Areas, servicesOn));
        var costs = (await stock.ListAtAsync(actor.BranchId, places, ct)).ToDictionary(b => b.Key, b => b.Value.AverageCost.Amount);
        var used = new Dictionary<Guid, decimal>();
        for (var i = 0; i < drafts.Count; i++)
        {
            var d = drafts[i];
            if (productMap[d.ProductId].Type != ProductType.Menu)
            {
                continue;
            }

            // A size's own recipe is for that size; the item's recipe is for one of its base unit.
            var own = byItem.GetValueOrDefault((d.ProductId, d.UnitId)) is { Count: > 0 } r ? r : null;
            var servings = own is not null ? d.Quantity.Value : d.QuantityInBase.Value;
            decimal cost = 0;
            foreach (var line in own ?? byItem.GetValueOrDefault((d.ProductId, productMap[d.ProductId].BaseUnitId)) ?? [])
            {
                if (ingredients.ContainsKey(line.ProductId))
                {
                    var quantity = line.QuantityInBase * servings;
                    used[line.ProductId] = used.GetValueOrDefault(line.ProductId) + quantity;
                    cost += quantity * costs.GetValueOrDefault(line.ProductId);
                }
            }

            drafts[i] = d with { RecipeCost = new Money(cost) };
        }

        return used.Select(u => new IngredientUse(u.Key, ingredients[u.Key].BaseUnitId, new Quantity(u.Value), places[u.Key])).Where(u => u.Quantity > Quantity.Zero).ToList();
    }
}
