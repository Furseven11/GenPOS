using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Sprint 08e on the real database: food settings, sold-out menu items and a take-out sale with an add-on.</summary>
public sealed class FoodPersistenceTests : IAsyncLifetime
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

    [Fact]
    public async Task Settings_availability_and_a_take_out_sale_with_an_add_on_round_trip()
    {
        await _db.CreateBusinessAsync();
        await InScopeAsync(async sp => await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        await InScopeAsync(async sp => { await TestShift.EnsureOpenAsync(sp); return 0; });
        var order = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "ORDER").Select(u => u.Id).SingleAsync());
        var vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.Vat).Select(t => t.Id).SingleAsync());
        var (adobo, rice) = await InScopeAsync(async sp =>
        {
            var products = sp.GetRequiredService<ProductManagementHandler>();
            var a = await products.CreateAsync(new CreateProductCommand("ADOBO", "Pork adobo", null, ProductType.Menu, order, vat, null, null, false, null, 60m));
            var r = await products.CreateAsync(new CreateProductCommand("RICE", "Plain rice", null, ProductType.Menu, order, vat, null, null, false, null, 15m));
            return (a, r);
        });
        var group = new AddOnGroup(Guid.CreateVersion7(), "Rice", 0, 1, [new("Plain rice", rice), new("Spicy")], [adobo], []);
        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<FoodHandler>().SaveSettingsAsync(new SaveFoodSettingsCommand(new FoodSettings(true, OrderType.TakeOut, null, [group])));
            return 0;
        });

        var settings = await InScopeAsync(sp => sp.GetRequiredService<FoodHandler>().GetSettingsAsync());
        settings.Enabled.ShouldBeTrue();
        settings.AddOnGroups.Single().Options.Select(o => o.Name).ShouldBe(["Plain rice", "Spicy"]);

        await InScopeAsync(sp => sp.GetRequiredService<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand([adobo], false)));
        (await InScopeAsync(sp => sp.GetRequiredService<TillService>().ListTilesAsync(null, null, menuOnly: true))).Select(t => t.ProductId).ShouldBe([rice]);
        await InScopeAsync(sp => sp.GetRequiredService<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand([adobo], true)));
        (await _db.WithDbAsync(db => db.MenuAvailability.SingleAsync())).Available.ShouldBeTrue();

        var cart = new CartInput(PriceMode.Auto,
            [new CartLineInput(adobo, order, 1, Note: "Spicy"), new CartLineInput(rice, order, 1, AddOnOf: 0, AddOnGroupId: group.Id)],
            OrderType: OrderType.TakeOut);
        await InScopeAsync(sp => sp.GetRequiredService<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 100m)])));

        var sale = await _db.WithDbAsync(db => db.Sales.SingleAsync());
        sale.OrderType.ShouldBe(OrderType.TakeOut);
        sale.Total.Amount.ShouldBe(75m);
        sale.Lines[0].Note.ShouldBe("Spicy");
        sale.Lines[1].ParentLineNumber.ShouldBe(1);
        (await _db.WithDbAsync(db => db.StockMovements.CountAsync(m => m.DocumentId == sale.Id))).ShouldBe(0);
    }

    [Fact]
    public async Task An_open_order_is_saved_sent_to_the_kitchen_and_paid_on_the_real_database()
    {
        await _db.CreateBusinessAsync();
        await InScopeAsync(async sp => await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        await InScopeAsync(async sp => { await TestShift.EnsureOpenAsync(sp); return 0; });
        var unit = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "ORDER").Select(u => u.Id).SingleAsync());
        var vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.Vat).Select(t => t.Id).SingleAsync());
        var adobo = await InScopeAsync(sp => sp.GetRequiredService<ProductManagementHandler>()
            .CreateAsync(new CreateProductCommand("ADOBO", "Pork adobo", null, ProductType.Menu, unit, vat, null, null, false, null, 60m)));
        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<FoodHandler>().SaveSettingsAsync(new SaveFoodSettingsCommand(
                new FoodSettings(true, OrderType.DineIn, null, [], KitchenTickets: true)));
            return 0;
        });
        var cart = new CartInput(PriceMode.Auto, [new CartLineInput(adobo, unit, 2)], OrderType: OrderType.DineIn);

        var opened = await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>()
            .SaveAsync(new SaveOpenOrderCommand(null, "Juan", OrderType.DineIn, 2, cart)));
        var second = await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>()
            .SaveAsync(new SaveOpenOrderCommand(null, null, OrderType.TakeOut, 0, cart)));
        var sent = await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>()
            .SendToKitchenAsync(opened.Id, Application.Abstractions.Hardware.PaperWidth.Mm80));

        second.Label.ShouldBe("#2");
        sent.Tickets.Single().StationName.ShouldBe("Kitchen");
        (await _db.WithDbAsync(db => db.KitchenTickets.SingleAsync())).Number.ShouldBe(1);
        var list = await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>().ListAsync());
        list.Select(r => r.Label).ShouldBe(["#1 Juan", "#2"]);
        list[0].Total.ShouldBe(120m);

        await InScopeAsync(sp => sp.GetRequiredService<CheckoutHandler>()
            .CompleteAsync(new CompleteSaleCommand(sent.Order!.Cart, [new TenderInput("CASH", 120m)], OpenOrderId: opened.Id)));

        var row = await _db.WithDbAsync(db => db.OpenOrders.SingleAsync(o => o.Id == opened.Id));
        row.Status.ShouldBe(OpenOrderStatus.Paid);
        row.SaleId.ShouldBe(await _db.WithDbAsync(db => db.Sales.Select(s => s.Id).SingleAsync()));
        (await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>().ListAsync())).Single().Label.ShouldBe("#2");
    }
}
