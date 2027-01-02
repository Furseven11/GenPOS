using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Reports;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>The Inventory value report on a counter (docs/SPRINT-52.md), from real deliveries, sales, corrections and counts.</summary>
public sealed class InventoryValuePersistenceTests : IAsyncLifetime
{
    private LocalDatabase _db = null!;
    private Guid _piece;
    private Guid _vat;

    public async Task InitializeAsync()
    {
        _db = await LocalDatabase.CreateAsync();
        await _db.CreateBusinessAsync();
        await InScopeAsync(sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        await InScopeAsync(async sp => { await TestShift.EnsureOpenAsync(sp); return 0; });
        _piece = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync());
        _vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.Vat).Select(t => t.Id).SingleAsync());
    }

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

    private Task<Guid> ProductAsync(string sku, BusinessArea? areas = null) => InScopeAsync(sp => sp.GetRequiredService<ProductManagementHandler>()
        .CreateAsync(new CreateProductCommand(sku, sku, null, ProductType.Stock, _piece, _vat, null, null, false, null, 20, Areas: areas)));

    private Task PostAsync(StockDocumentType type, Guid product, decimal quantity, decimal cost = 0, StockLineDirection direction = StockLineDirection.In,
        AdjustmentReason? reason = null, BusinessArea? from = null, BusinessArea? to = null) => InScopeAsync(async sp =>
    {
        await sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, type, null, null, reason, null,
            [new StockLineInput(product, _piece, quantity, cost, direction)], Post: true, Area: from, ToArea: to));
        return 0;
    });

    private Task<Guid> SellAsync(Guid product, decimal quantity) => InScopeAsync(async sp => (await sp.GetRequiredService<CheckoutHandler>()
        .CompleteAsync(new CompleteSaleCommand(new CartInput(PriceMode.Auto, [new CartLineInput(product, _piece, quantity)]), [new TenderInput("CASH", 5000)]))).SaleId);

    /// <summary>Counts these items and posts it.</summary>
    private Task<Guid> CountAsync(params (Guid Product, decimal Counted)[] items) => InScopeAsync(async sp =>
    {
        var inventory = sp.GetRequiredService<InventoryHandler>();
        var id = await inventory.StartCountAsync(new StartCountCommand(null, false));
        foreach (var (product, counted) in items)
        {
            await inventory.SetCountedAsync(new SetCountedCommand(id, product, counted));
        }

        await inventory.PostAsync(new PostStockDocumentCommand(id));
        return id;
    });

    private Task<InventoryValueView> ReportAsync(BusinessArea? area = null, int daysAgo = 0) => InScopeAsync(async sp =>
    {
        var reports = sp.GetRequiredService<ReportsHandler>();
        var (today, _) = await reports.ResolveAsync(ReportPeriod.Today);
        return await reports.InventoryValueAsync(today.AddDays(-daysAgo), today.AddDays(-daysAgo), area);
    });

    private static InventoryValueRow Row(InventoryValueView view, string sku) => view.Report.Rows.Single(r => r.Sku == sku);

    private static void AddsUp(InventoryValueView view) =>
        view.Report.Rows.ShouldAllBe(r => r.Beginning + r.Added - r.Sold + r.OutReturn == r.Ending);

    [Fact]
    public async Task Each_kind_of_change_is_in_its_own_column_and_the_line_adds_up()
    {
        var soap = await ProductAsync("SOAP");
        var same = await ProductAsync("SAME");
        await ProductAsync("NONE");
        await PostAsync(StockDocumentType.Opening, soap, 10, 15);
        await PostAsync(StockDocumentType.Opening, same, 4, 0);
        await SellAsync(soap, 3);
        var wrong = await SellAsync(soap, 2);
        await InScopeAsync(sp => sp.GetRequiredService<CheckoutHandler>().VoidAsync(new VoidSaleCommand(wrong, "Wrong item")));
        await PostAsync(StockDocumentType.Adjustment, soap, 2, direction: StockLineDirection.Out, reason: AdjustmentReason.Expired);
        await CountAsync((soap, 4), (same, 4));

        var view = await ReportAsync();
        AddsUp(view);
        var s = Row(view, "SOAP");
        (s.Beginning, s.Added, s.Sold, s.OutReturn, s.Ending, s.Actual, s.Variance, s.Cost, s.Value).ShouldBe((0m, 10m, 3m, -2m, 5m, 4m, -1m, 15m, 60m));
        var counted = Row(view, "SAME"); // counted and right: no difference, and it still says that it was counted
        (counted.Actual, counted.Variance, counted.Cost, counted.LacksCost).ShouldBe((4m, 0m, null, true));
        var none = Row(view, "NONE");
        (none.IsOut, none.Actual, none.Variance, none.Moved).ShouldBe((true, null, null, false));
        (view.Report.Value, view.Report.NoCost, view.Report.Out, view.Report.Counted, view.Report.VarianceValue).ShouldBe((60m, 1, 1, 2, -15m));

        // The totals agree with the report of the stock now.
        var table = await InScopeAsync(async sp => await sp.GetRequiredService<ReportsHandler>().RunAsync(ReportKind.StockOnHand, view.From, view.To));
        table.Totals![^1].ShouldBe("60.00");
    }

    [Fact]
    public async Task An_earlier_day_has_the_stock_and_the_cost_of_then()
    {
        var rice = await ProductAsync("RICE");
        await PostAsync(StockDocumentType.Opening, rice, 10, 40);
        await SellAsync(rice, 4);
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE stock_movements SET occurred_at = replace(occurred_at, substr(occurred_at, 1, 10), date(substr(occurred_at, 1, 10), '-5 days'))"));
        await PostAsync(StockDocumentType.Delivery, rice, 6, 60);

        var before = await ReportAsync(daysAgo: 5);
        AddsUp(before);
        var then = Row(before, "RICE");
        (then.Beginning, then.Added, then.Sold, then.Ending, then.Cost, then.Value).ShouldBe((0m, 10m, 4m, 6m, 40m, 240m));
        var now = Row(await ReportAsync(), "RICE");
        (now.Beginning, now.Added, now.Ending, now.Cost, now.Value).ShouldBe((6m, 6m, 12m, 50m, 600m));
        Row(await ReportAsync(daysAgo: 3), "RICE").ShouldSatisfyAllConditions(r => r.Beginning.ShouldBe(6m), r => r.Moved.ShouldBeFalse(), r => r.Value.ShouldBe(240m));
    }

    [Fact]
    public async Task Each_service_has_only_its_own_stock()
    {
        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<StoreModulesHandler>().SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, true, false, false, false)));
            return 0;
        });
        var cola = await ProductAsync("COLA", BusinessArea.Store | BusinessArea.Carinderia);
        await ProductAsync("SOAP", BusinessArea.Store);
        await PostAsync(StockDocumentType.Opening, cola, 24, 15, from: BusinessArea.Store);
        await PostAsync(StockDocumentType.ServiceTransfer, cola, 6, from: BusinessArea.Store, to: BusinessArea.Carinderia);

        var store = await ReportAsync(BusinessArea.Store);
        var food = await ReportAsync(BusinessArea.Carinderia);
        AddsUp(store);
        AddsUp(food);
        store.Report.Rows.Select(r => r.Sku).ShouldBe(["COLA", "SOAP"]);
        (Row(store, "COLA").OutReturn, Row(store, "COLA").Ending, store.Report.Value).ShouldBe((-6m, 18m, 270m));
        food.Report.Rows.Select(r => r.Sku).ShouldBe(["COLA"]);
        (Row(food, "COLA").Added, Row(food, "COLA").Ending, food.Report.Value).ShouldBe((6m, 6m, 90m));
        var all = await ReportAsync();
        AddsUp(all);
        (Row(all, "COLA").Ending, all.Report.Value).ShouldBe((24m, 360m));
    }

    [Fact]
    public async Task Somebody_who_may_not_see_costs_gets_the_quantities_only()
    {
        var soap = await ProductAsync("SOAP");
        await PostAsync(StockDocumentType.Opening, soap, 10, 15);
        var role = await InScopeAsync(sp => sp.GetRequiredService<RoleManagementHandler>().CreateAsync(
            new CreateRoleCommand("STOCKER", "Stock clerk", [Permissions.ReportsView, Permissions.InventoryView])));
        var branch = await _db.WithDbAsync(db => db.Branches.Select(b => b.Id).SingleAsync());
        await InScopeAsync(sp => sp.GetRequiredService<UserManagementHandler>().CreateAsync(
            new CreateUserCommand("counter", "Counter", "482615", null, [branch], [new RoleAssignmentInput(role, null)])));
        await InScopeAsync(sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("counter", "482615"));
        var view = await ReportAsync();
        view.ShowsCost.ShouldBeFalse();
        (Row(view, "SOAP").Ending, Row(view, "SOAP").Cost, view.Report.Value).ShouldBe((10m, null, 0m));
    }
}
