using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Compliance;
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
        (await InScopeAsync(sp => sp.GetRequiredService<TillService>().ListTilesAsync(null, null, exceptMenu: true)))
            .ShouldNotContain(t => t.ProductId == adobo || t.ProductId == rice);
        (await InScopeAsync(sp => sp.GetRequiredService<TillService>().ListCategoriesAsync(TillProducts.MenuOnly))).ShouldBeEmpty();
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

    [Fact]
    public async Task A_split_group_bill_with_service_charge_round_trips_on_the_real_database()
    {
        await _db.CreateBusinessAsync();
        await InScopeAsync(async sp => await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        await InScopeAsync(async sp => { await TestShift.EnsureOpenAsync(sp); return 0; });
        var unit = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "ORDER").Select(u => u.Id).SingleAsync());
        var vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.Vat).Select(t => t.Id).SingleAsync());
        var (adobo, tea) = await InScopeAsync(async sp =>
        {
            var products = sp.GetRequiredService<ProductManagementHandler>();
            return (await products.CreateAsync(new CreateProductCommand("ADOBO", "Pork adobo", null, ProductType.Menu, unit, vat, null, null, false, null, 60m)),
                await products.CreateAsync(new CreateProductCommand("TEA", "Iced tea", null, ProductType.Menu, unit, vat, null, null, false, null, 25m)));
        });
        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<FoodHandler>().SaveSettingsAsync(new SaveFoodSettingsCommand(
                new FoodSettings(true, OrderType.DineIn, null, [], ServiceChargePercent: 10m, Tips: true)));
            return 0;
        });
        var cart = new CartInput(PriceMode.Auto, [new CartLineInput(adobo, unit, 2), new CartLineInput(tea, unit, 2)], OrderType: OrderType.DineIn);
        var order = await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>().SaveAsync(new SaveOpenOrderCommand(null, "Lolas", OrderType.DineIn, 2, cart)));
        var bill = await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>()
            .PrintBillAsync(new PrintBillCommand(order.Id), Application.Abstractions.Hardware.PaperWidth.Mm58));
        bill.Total.ShouldBe(187m); // ₱170 + 10 %

        // Bill 1: one adobo and one tea for two seniors who each ate one item.
        var lines = bill.Order.Cart.Lines;
        var part = bill.Order.Cart with
        {
            Lines = [lines[0] with { Quantity = 1, Picks = [new SpecialPick(0, 1)] }, lines[1] with { Quantity = 1, Picks = [new SpecialPick(1, 1)] }],
            Special = new SpecialDiscountInput("SC", "Lola Remedios", "OSCA-111", null, [new BeneficiaryInput("Lolo Jose", "OSCA-222")], GroupSplit.PickItems),
        };
        await InScopeAsync(sp => sp.GetRequiredService<CheckoutHandler>()
            .CompleteAsync(new CompleteSaleCommand(part, [new TenderInput("CASH", 100m)], OpenOrderId: order.Id, Tip: 10m)));

        var sale = await _db.WithDbAsync(db => db.Sales.SingleAsync());
        sale.Beneficiaries.Select(b => b.Name).ShouldBe(["Lola Remedios", "Lolo Jose"]);
        sale.Beneficiaries.Sum(b => b.SpecialDiscount.Amount).ShouldBe(sale.SpecialDiscounts.Amount);
        sale.SpecialSplit.ShouldBe(GroupSplit.PickItems);
        sale.Lines.Last().PriceSource.ShouldBe(LinePriceSource.ServiceCharge);
        sale.Lines[0].SpecialShare.ShouldBe(1m);
        (await _db.WithDbAsync(db => db.CashMovements.CountAsync(m => m.Reason == Domain.Cash.CashReason.Tip))).ShouldBe(1);

        var row = await _db.WithDbAsync(db => db.OpenOrders.SingleAsync());
        row.Status.ShouldBe(OpenOrderStatus.Open);
        var rest = await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>().GetAsync(order.Id));
        rest.Cart.Lines.Select(l => l.Quantity).ShouldBe([1m, 1m]);
        rest.BillPrints.ShouldBe(1);
        rest.Payments!.Single().Total.ShouldBe(sale.Total.Amount);
    }

    [Fact]
    public async Task Delivery_channels_and_the_food_reports_run_on_the_real_database()
    {
        await _db.CreateBusinessAsync();
        await InScopeAsync(async sp => await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        await InScopeAsync(async sp => { await TestShift.EnsureOpenAsync(sp); return 0; });
        var unit = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "ORDER").Select(u => u.Id).SingleAsync());
        var vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.Vat).Select(t => t.Id).SingleAsync());
        var adobo = await InScopeAsync(sp => sp.GetRequiredService<ProductManagementHandler>()
            .CreateAsync(new CreateProductCommand("ADOBO", "Pork adobo", null, ProductType.Menu, unit, vat, null, null, false, null, 60m)));
        var grab = new DeliveryChannel(Guid.CreateVersion7(), "GrabFood", 30m, 0m, 0m, null, [new ChannelPrice(adobo, 80m)]);
        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<FoodHandler>().SaveSettingsAsync(new SaveFoodSettingsCommand(
                new FoodSettings(true, OrderType.DineIn, null, [], ServiceChargePercent: 10m, Channels: [grab])));
            return 0;
        });
        var dineIn = new CartInput(PriceMode.Auto, [new CartLineInput(adobo, unit, 2)], OrderType: OrderType.DineIn);
        var order = await InScopeAsync(sp => sp.GetRequiredService<OpenOrderHandler>().SaveAsync(new SaveOpenOrderCommand(null, "Juan", OrderType.DineIn, 2, dineIn)));
        await InScopeAsync(sp => sp.GetRequiredService<CheckoutHandler>()
            .CompleteAsync(new CompleteSaleCommand(order.Cart, [new TenderInput("CASH", 132m)], OpenOrderId: order.Id)));
        var delivery = new CartInput(PriceMode.Auto, [new CartLineInput(adobo, unit, 1)], OrderType: OrderType.Delivery, ChannelId: grab.Id,
            ChannelOrderId: "GF-7");
        await InScopeAsync(sp => sp.GetRequiredService<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(delivery, [new TenderInput("CASH", 80m)])));
        await InScopeAsync(async sp => await sp.GetRequiredService<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand([adobo], false)));

        var sale = await _db.WithDbAsync(db => db.Sales.SingleAsync(s => s.ChannelId != null));
        sale.ChannelName.ShouldBe("GrabFood");
        sale.ChannelOrderId.ShouldBe("GF-7");
        sale.ChannelCommissionPercent.ShouldBe(30m);
        sale.ChannelCommission.Amount.ShouldBe(24m);
        sale.Lines.Single().PriceSource.ShouldBe(LinePriceSource.Channel);
        (await _db.WithDbAsync(db => db.Sales.SingleAsync(s => s.ChannelId == null))).GuestCount.ShouldBe(2);

        var types = await InScopeAsync(async sp =>
        {
            var reports = sp.GetRequiredService<Application.Reports.ReportsHandler>();
            var (from, to) = await reports.ResolveAsync(Application.Reports.ReportPeriod.Today);
            return (await reports.RunAsync(Application.Reports.ReportKind.FoodByOrderType, from, to),
                await reports.RunAsync(Application.Reports.ReportKind.FoodByChannel, from, to),
                await reports.RunAsync(Application.Reports.ReportKind.FoodSoldOut, from, to),
                await reports.RunAsync(Application.Reports.ReportKind.FoodKitchenCancels, from, to));
        });
        types.Item1.Rows.Select(r => r[0]).ShouldBe(["Dine-in", "Delivery"]);
        types.Item1.Rows[0].ShouldBe(["Dine-in", "1", "2", "132.00", "132.00", "66.00", "12.00"]);
        types.Item2.Rows.Single().ShouldBe(["GrabFood", "1", "80.00", "24.00", "56.00", "80.00"]);
        types.Item3.Rows.Single()[0].ShouldBe("Pork adobo");
        types.Item3.Rows.Single()[2].ShouldBe("Still sold out");
        types.Item4.Rows.ShouldBeEmpty();
    }
}
