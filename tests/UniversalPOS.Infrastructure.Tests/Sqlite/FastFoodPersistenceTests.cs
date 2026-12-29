using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Reports;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Sprint 12 on the real database: a paid meal with sizes and a recipe, the ready list, the reports and a void.</summary>
public sealed class FastFoodPersistenceTests : IAsyncLifetime
{
    private LocalDatabase _db = null!;

    public async Task InitializeAsync() => _db = await LocalDatabase.CreateAsync();

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        LocalDatabase.DeleteDirectory(_db.Directory);
    }

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _db.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private Task DoAsync(Func<IServiceProvider, Task> action) => InScopeAsync(async sp =>
    {
        await action(sp);
        return 0;
    });

    [Fact]
    public async Task A_meal_with_sizes_and_a_recipe_goes_from_set_up_to_reports_and_a_void()
    {
        await _db.CreateBusinessAsync();
        await InScopeAsync(sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        await DoAsync(sp => TestShift.EnsureOpenAsync(sp));
        Task<Guid> UnitAsync(string code) => _db.WithDbAsync(db => db.Units.Where(u => u.Code == code).Select(u => u.Id).SingleAsync());
        var (order, kg, g) = (await UnitAsync("ORDER"), await UnitAsync("KG"), await UnitAsync("G"));
        var vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.Vat).Select(t => t.Id).SingleAsync());
        Task<Guid> ProductAsync(string sku, string name, ProductType type, Guid unit, decimal price) => InScopeAsync(sp =>
            sp.GetRequiredService<ProductManagementHandler>().CreateAsync(new CreateProductCommand(sku, name, null, type, unit, vat, null, null, false, null, price)));
        var burger = await ProductAsync("BURGER", "Cheeseburger", ProductType.Menu, order, 99);
        var coffee = await ProductAsync("COFFEE", "Iced coffee", ProductType.Menu, order, 80);
        var beans = await ProductAsync("BEANS", "Coffee beans", ProductType.Stock, kg, 900);
        await DoAsync(sp => sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "Supplier", null, null,
            null, [new StockLineInput(beans, kg, 1, 800m)], Post: true, Area: BusinessArea.FastFood)));

        await DoAsync(sp => sp.GetRequiredService<StoreModulesHandler>().SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, false, true, false))));
        await DoAsync(sp => sp.GetRequiredService<FastFoodHandler>().SaveSizesAsync(new SaveSizesCommand(coffee, [new("Medium", 80), new("Large", 95)])));
        var (medium, large) = (await UnitAsync("MEDIUM"), await UnitAsync("LARGE"));
        await DoAsync(sp => sp.GetRequiredService<RecipeHandler>().SaveAsync(new SaveRecipeCommand(coffee, order, [new(beans, g, 18)])));
        var part = new MealPart(Guid.CreateVersion7(), "Drink", [new MealChoice(coffee, medium, 60, large, 75)]);
        var meal = new MealOffer(Guid.CreateVersion7(), "Combo", [burger], [], [part]);
        await DoAsync(sp => sp.GetRequiredService<FastFoodHandler>().SaveSettingsAsync(new SaveFastFoodCommand(
            new FastFoodSettings([new FastCategory(Guid.CreateVersion7(), "All", [coffee, burger])], [meal]))));
        var board = await InScopeAsync(sp => sp.GetRequiredService<FastFoodHandler>().BoardAsync());
        board.Categories.Single().Tiles.Select(t => (t.Name, t.Price, t.HasSizes, t.HasMeals)).ShouldBe([("Iced coffee", 80m, true, false), ("Cheeseburger", 99m, false, true)]);

        var cart = new CartInput(PriceMode.Auto,
        [
            new CartLineInput(burger, order, 2, MealId: meal.Id, MealLarge: true),
            new CartLineInput(coffee, large, 2, AddOnOf: 0, AddOnGroupId: part.Id),
            new CartLineInput(coffee, medium, 1),
        ], OrderType: OrderType.TakeOut, FastFood: true);
        var paid = await InScopeAsync(sp => sp.GetRequiredService<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 500)])));
        paid.Total.ShouldBe(2 * (99 + 75) + 80);
        paid.OrderCode.ShouldBe("A1");
        paid.KitchenTickets!.Count.ShouldBe(1);
        (await _db.WithDbAsync(db => db.StockBalances.SingleAsync(b => b.ProductId == beans))).OnHand.Value.ShouldBe(0.946m);
        var sale = await _db.WithDbAsync(db => db.Sales.SingleAsync());
        (sale.OrderCode, sale.Lines[0].MealName, sale.CostTotal.Amount).ShouldBe(("A1", "Combo (Large)", 43.2m));

        var today = await InScopeAsync(sp => sp.GetRequiredService<ReportsHandler>().ResolveAsync(ReportPeriod.Today));
        Task<ReportTable> ReportAsync(ReportKind kind) => InScopeAsync(sp => sp.GetRequiredService<ReportsHandler>().RunAsync(kind, today.From, today.To));
        (await ReportAsync(ReportKind.FastSizes)).Rows.Select(r => (r[1], r[2])).ShouldBe([("Cheeseburger", "2"), ("Iced coffee (Large)", "2"), ("Iced coffee (Medium)", "1")]);
        (await ReportAsync(ReportKind.FastMeals)).Rows.Single().ShouldBe(["Combo (Large)", "Cheeseburger", "2", "1", "348.00"]);
        var used = (await ReportAsync(ReportKind.IngredientsUsed)).Rows.Single();
        (used[1], used[2], used[3], used[4]).ShouldBe(("Coffee beans", "0.054", "KG", "43.20"));
        (await ReportAsync(ReportKind.FoodCost)).Rows.Count.ShouldBe(2);
        (await ReportAsync(ReportKind.FastLateOrders)).Totals![1].ShouldBe("0 late of 1");

        var list = await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>().ReadyListAsync());
        await DoAsync(sp => sp.GetRequiredService<OpenOrderHandler>().MarkReadyAsync(list.Preparing.Single().Id));
        (await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>().ReadyListAsync())).Ready.Count.ShouldBe(1);
        (await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>().NextCodeAsync())).ShouldBe("A2");

        await DoAsync(sp => sp.GetRequiredService<CheckoutHandler>().VoidAsync(new VoidSaleCommand(paid.SaleId, "Wrong order")));
        (await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>().ReadyListAsync())).Waiting.ShouldBe(0);
        (await _db.WithDbAsync(db => db.StockBalances.SingleAsync(b => b.ProductId == beans))).OnHand.Value.ShouldBe(1m);
        (await ReportAsync(ReportKind.IngredientsUsed)).Rows.ShouldBeEmpty();
    }
}
