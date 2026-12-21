using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Reports;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 08e Step 4: delivery channels (own prices, commission), covers and server on sales, food reports, X/Z food lines.</summary>
public sealed class SalesDeliveryTests : IDisposable
{
    private const string OwnerPin = "135790";

    private readonly TestApp _app = new();

    private FakeStore Store => _app.Store;
    private OpenOrderHandler Orders => _app.Get<OpenOrderHandler>();
    private CheckoutHandler Checkout => _app.Get<CheckoutHandler>();
    private TillService Till => _app.Get<TillService>();
    private FoodHandler Food => _app.Get<FoodHandler>();

    public void Dispose() => _app.Dispose();

    private Guid Unit(string code) => Store.Units.Single(u => u.Code == code).Id;

    private Guid Tax(string code) => Store.TaxCategories.Single(t => t.Code == code).Id;

    private sealed record Menu(Guid Adobo, Guid Rice, Guid IcedTea, AddOnGroup RiceGroup, DeliveryChannel Grab, FoodSettings Settings);

    /// <summary>Adobo ₱60, rice ₱15 (add-on at its own price), iced tea ₱25. GrabFood: adobo ₱80, others +20 % rounded up to ₱5, 30 % commission.</summary>
    private async Task<Menu> SetUpAsync(Func<FoodSettings, FoodSettings>? change = null)
    {
        await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", OwnerPin);
        var ulam = await _app.Get<CatalogSetupHandler>().SaveCategoryAsync(new SaveCategoryCommand(null, "Ulam", null));
        var products = _app.Get<ProductManagementHandler>();
        Task<Guid> Item(string sku, string name, decimal price) =>
            products.CreateAsync(new CreateProductCommand(sku, name, null, ProductType.Menu, Unit("ORDER"), Tax(DefaultTaxCategories.Vat), ulam,
                null, false, null, price));
        var adobo = await Item("ADOBO", "Pork adobo", 60m);
        var rice = await Item("RICE", "Plain rice", 15m);
        var tea = await Item("TEA", "Iced tea", 25m);
        var riceGroup = new AddOnGroup(Guid.CreateVersion7(), "Rice", 0, 1, [new("Plain rice", rice)], [adobo], []);
        var grab = new DeliveryChannel(Guid.CreateVersion7(), "GrabFood", 30m, 20m, 5m, "GCASH", [new ChannelPrice(adobo, 80m)]);
        var settings = new FoodSettings(true, OrderType.DineIn, null, [riceGroup], Channels: [grab]);
        settings = change?.Invoke(settings) ?? settings;
        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(settings));
        return new Menu(adobo, rice, tea, riceGroup, grab, await Food.GetSettingsAsync());
    }

    private static CartInput Cart(OrderType type, params CartLineInput[] lines) => new(PriceMode.Auto, lines, OrderType: type);

    private CartLineInput[] Round(Menu m) =>
    [
        new(m.Adobo, Unit("ORDER"), 2),
        new(m.Rice, Unit("ORDER"), 2, AddOnOf: 0, AddOnGroupId: m.RiceGroup.Id),
        new(m.IcedTea, Unit("ORDER"), 1),
    ];

    private CartLineInput[] OneEach(Menu m) =>
    [
        new(m.Adobo, Unit("ORDER"), 1),
        new(m.Rice, Unit("ORDER"), 1, AddOnOf: 0, AddOnGroupId: m.RiceGroup.Id),
        new(m.IcedTea, Unit("ORDER"), 1),
    ];

    private static string Text(ReceiptDocument d) => string.Join("\n", ReceiptBuilder.ToText(d));

    [Fact]
    public void A_channel_price_is_its_own_price_or_the_store_price_marked_up_and_rounded_up()
    {
        var adobo = Guid.CreateVersion7();
        var channel = new DeliveryChannel(Guid.CreateVersion7(), "foodpanda", 25m, 20m, 5m, null, [new ChannelPrice(adobo, 80m)]);

        channel.PriceFor(adobo, true, new Money(60m)).ShouldBe((new Money(80m), true));
        channel.PriceFor(adobo, false, new Money(60m)).ShouldBe((new Money(75m), true)); // another unit: 72 → 75
        channel.PriceFor(Guid.CreateVersion7(), true, new Money(15m)).ShouldBe((new Money(20m), true)); // 18 → 20
        (channel with { RoundTo = 0 }).PriceFor(Guid.CreateVersion7(), true, new Money(15.5m)).Price.ShouldBe(new Money(18.6m));
        (channel with { MarkupPercent = 0, Prices = null }).PriceFor(adobo, true, new Money(60m)).ShouldBe((new Money(60m), false));

        Should.Throw<DomainException>(() => (channel with { CommissionPercent = 61m }).Validate());
        Should.Throw<DomainException>(() => (channel with { Prices = [new ChannelPrice(adobo, 1m), new ChannelPrice(adobo, 2m)] }).Validate());
        Should.Throw<DomainException>(() => new FoodSettings(true, OrderType.DineIn, null, [], Channels: [channel, channel with { Id = Guid.CreateVersion7() }])
            .Validate());
    }

    [Fact]
    public async Task A_delivery_sale_uses_the_channel_prices_and_keeps_its_order_number_and_commission()
    {
        var m = await SetUpAsync();
        var walkIn = await Till.PriceAsync(Cart(OrderType.Delivery, OneEach(m)));
        walkIn.Total.ShouldBe(100m); // delivery with no channel: store prices

        var cart = Cart(OrderType.Delivery, OneEach(m)) with { ChannelId = m.Grab.Id, ChannelOrderId = "GF-123" };
        var priced = await Till.PriceAsync(cart);
        priced.Lines.Select(l => l.UnitPrice).ShouldBe([80m, 20m, 30m]);
        priced.Lines.ShouldAllBe(l => l.PriceSource == LinePriceSource.Channel);
        priced.Total.ShouldBe(130m);
        priced.ChannelName.ShouldBe("GrabFood");

        var result = await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("GCASH", 130m, "GF-123")]));
        var sale = Store.Sales.Single(s => s.Id == result.SaleId);
        sale.ChannelName.ShouldBe("GrabFood");
        sale.ChannelOrderId.ShouldBe("GF-123");
        sale.ChannelCommissionPercent.ShouldBe(30m);
        sale.ChannelCommission.Amount.ShouldBe(39m);
        var receipt = Text(await Checkout.GetReceiptAsync(sale.Id, PaperWidth.Mm80));
        receipt.ShouldContain("DELIVERY");
        receipt.ShouldContain("GrabFood #GF-123");

        // A channel goes only on a delivery order, and only while it is switched on.
        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(cart with { OrderType = OrderType.DineIn }));
        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(m.Settings with { Channels = [m.Grab with { Active = false }] }));
        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(cart));
    }

    [Fact]
    public async Task An_open_delivery_order_keeps_its_channel_and_a_paid_order_gives_the_sale_its_guests_and_server()
    {
        var m = await SetUpAsync();
        var delivery = await Orders.SaveAsync(new SaveOpenOrderCommand(null, "Rider", OrderType.Delivery, 0,
            Cart(OrderType.Delivery, OneEach(m)) with { ChannelId = m.Grab.Id, ChannelOrderId = "GF-9" }));
        delivery.Cart.ChannelId.ShouldBe(m.Grab.Id);
        delivery.Cart.ChannelOrderId.ShouldBe("GF-9");
        var bill = await Orders.PrintBillAsync(new PrintBillCommand(delivery.Id), PaperWidth.Mm80);
        bill.Total.ShouldBe(130m);
        Text(bill.Document).ShouldContain("GrabFood #GF-9");

        // The till must pay it with the same channel.
        await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(delivery.Cart with { ChannelId = null },
            [new TenderInput("CASH", 200m)], OpenOrderId: delivery.Id)));
        var paid = await Checkout.CompleteAsync(new CompleteSaleCommand(bill.Order.Cart, [new TenderInput("GCASH", 130m, "GF-9")], OpenOrderId: delivery.Id));
        Store.Sales.Single(s => s.Id == paid.SaleId).ChannelOrderId.ShouldBe("GF-9");

        // Dine-in for 3, paid on two bills: the guests count once, the server is who opened the order.
        var dineIn = await Orders.SaveAsync(new SaveOpenOrderCommand(null, "Barkada", OrderType.DineIn, 3, Cart(OrderType.DineIn, Round(m))));
        var lines = dineIn.Cart.Lines;
        var first = await Checkout.CompleteAsync(new CompleteSaleCommand(dineIn.Cart with { Lines = [lines[2]] }, [new TenderInput("CASH", 25m)],
            OpenOrderId: dineIn.Id));
        var left = await Orders.GetAsync(dineIn.Id);
        var second = await Checkout.CompleteAsync(new CompleteSaleCommand(left.Cart, [new TenderInput("CASH", 150m)], OpenOrderId: dineIn.Id));
        var owner = Store.Users.Single(u => u.Username == "owner").Id;
        Store.Sales.Single(s => s.Id == first.SaleId).GuestCount.ShouldBe(3);
        Store.Sales.Single(s => s.Id == second.SaleId).GuestCount.ShouldBe(0);
        Store.Sales.Single(s => s.Id == second.SaleId).ServerUserId.ShouldBe(owner);
    }

    [Fact]
    public async Task The_food_reports_and_the_x_reading_show_order_types_channels_service_charge_cancels_and_sold_out_times()
    {
        var m = await SetUpAsync(s => s with { KitchenTickets = true, ServiceChargePercent = 10m });
        await _app.Get<ShiftHandler>().OpenAsync(new OpenShiftCommand(1000));

        // Dine-in for 2: the iced tea is cancelled after it was sent; 2 adobo + 2 rice = ₱150 + ₱15 service charge.
        var order = await Orders.SaveAsync(new SaveOpenOrderCommand(null, "Juan", OrderType.DineIn, 2, Cart(OrderType.DineIn, Round(m))));
        var sent = await Orders.SendToKitchenAsync(order.Id, PaperWidth.Mm80);
        var teaLine = sent.Order!.Cart.Lines.Single(l => l.ProductId == m.IcedTea).OrderLineId!.Value;
        await Orders.CancelLineAsync(new CancelOrderLineCommand(order.Id, teaLine, 1, "Out of tea"), PaperWidth.Mm80);
        var left = await Orders.GetAsync(order.Id);
        var dine = await Checkout.CompleteAsync(new CompleteSaleCommand(left.Cart, [new TenderInput("CASH", 200m)], OpenOrderId: order.Id));
        dine.Total.ShouldBe(165m);

        // Take-out iced tea ₱25 (no service charge); GrabFood adobo ₱80 (30 % commission ₱24).
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(OrderType.TakeOut, new CartLineInput(m.IcedTea, Unit("ORDER"), 1)),
            [new TenderInput("CASH", 25m)]));
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(OrderType.Delivery, new CartLineInput(m.Adobo, Unit("ORDER"), 1)) with
        {
            ChannelId = m.Grab.Id, ChannelOrderId = "GF-1",
        }, [new TenderInput("GCASH", 80m, "GF-1")]));

        // Iced tea sold out at 09:00, back at 11:00 (store time).
        await Food.SetAvailabilityAsync(new SetMenuAvailabilityCommand([m.IcedTea], false));
        _app.Clock.Advance(TimeSpan.FromHours(2));
        await Food.SetAvailabilityAsync(new SetMenuAvailabilityCommand([m.IcedTea], true));

        var reports = _app.Get<ReportsHandler>();
        var day = new DateOnly(2026, 12, 12);
        Task<ReportTable> Run(ReportKind kind) => reports.RunAsync(kind, day, day);

        var types = await Run(ReportKind.FoodByOrderType);
        types.Rows.Select(r => r[0]).ShouldBe(["Dine-in", "Take-out", "Delivery"]);
        types.Rows[0].ShouldBe(["Dine-in", "1", "2", "165.00", "165.00", "82.50", "15.00"]);
        types.Totals!.ShouldBe(["Total", "3", "2", "270.00", "90.00", "135.00", "15.00"]);

        var channels = await Run(ReportKind.FoodByChannel);
        channels.Rows.Single().ShouldBe(["GrabFood", "1", "80.00", "24.00", "56.00", "80.00"]);

        var service = await Run(ReportKind.FoodServiceCharge);
        service.Rows.Single().ShouldBe(["2026-12-12", "1", "165.00", "15.00"]);
        service.Note!.ShouldContain("RA 11360");

        var dishes = await Run(ReportKind.FoodDishes);
        dishes.Rows.Select(r => r[1]).ShouldBe(["Pork adobo", "Plain rice", "Iced tea"]); // no service charge line
        dishes.Rows[0].ShouldBe(["1", "Pork adobo", "3", "2", "200.00"]);

        (await Run(ReportKind.FoodByServer)).Rows.Single()[1].ShouldBe("3");
        (await Run(ReportKind.FoodByHour)).Rows.Single()[0].ShouldBe("09:00-09:59");

        var cancels = await Run(ReportKind.FoodKitchenCancels);
        var cancel = cancels.Rows.Single();
        cancel[1].ShouldBe("#1 Juan");
        cancel[3].ShouldBe("1 Iced tea");
        cancel[4].ShouldBe("Out of tea");

        var soldOut = await Run(ReportKind.FoodSoldOut);
        soldOut.Rows.Single().Take(3).ShouldBe(["Iced tea", "2026-12-12 09:00", "2026-12-12 11:00"]);

        var x = Text(await _app.Get<ShiftHandler>().XReadingAsync(PaperWidth.Mm80));
        x.ShouldContain("BY ORDER TYPE");
        x.ShouldContain("Dine-in (1)");
        x.ShouldContain("Delivery (1)");
        x.ShouldContain("GrabFood (1)");
        x.ShouldContain("commission");
        x.ShouldContain("Service charge");
        sent.Tickets.ShouldNotBeEmpty();
    }
}
