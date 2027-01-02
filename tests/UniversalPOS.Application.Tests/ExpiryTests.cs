using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Tests;

/// <summary>Expiration dates on the counter (docs/SPRINT-51.md). Today is Dec 12, 2026 in Manila.</summary>
public sealed class ExpiryTests : IDisposable
{
    private static readonly DateOnly NextWeek = new(2026, 12, 19);
    private static readonly DateOnly March = new(2027, 3, 31);
    private readonly TestApp _app = new();
    private Guid _pc;

    private FakeStore Store => _app.Store;
    private InventoryHandler Inventory => _app.Get<InventoryHandler>();
    private ExpiryHandler Expiry => _app.Get<ExpiryHandler>();

    public void Dispose() => _app.Dispose();

    private async Task<Guid> SetUpAsync()
    {
        var business = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", "135790");
        await _app.Get<UserManagementHandler>().CreateAsync(new CreateUserCommand("carl", "Carl Cashier", "975310", null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
        _pc = Store.Units.Single(u => u.Code == "PC").Id;
        return await _app.Get<ProductManagementHandler>().CreateAsync(new CreateProductCommand("SHAMPOO", "Shampoo", null, ProductType.Stock, _pc,
            Store.TaxCategories.Single(t => t.Code == "VAT").Id, null, null, false));
    }

    private Task<EditStockDocumentResult> DeliverAsync(Guid item, params (decimal Quantity, DateOnly? Date)[] lines) => Inventory.SaveAsync(new EditStockDocumentCommand(null,
        StockDocumentType.Delivery, null, null, null, null, lines.Select(l => new StockLineInput(item, _pc, l.Quantity, 10m, ExpiresOn: l.Date)).ToList(), Post: true));

    private Task<EditStockDocumentResult> CorrectAsync(Guid item, decimal quantity, AdjustmentReason reason) => Inventory.SaveAsync(new EditStockDocumentCommand(null,
        StockDocumentType.Adjustment, null, null, reason, null, [new StockLineInput(item, _pc, quantity, Direction: StockLineDirection.Out)], Post: true));

    private void Pass(int days) => _app.Clock.UtcNow = _app.Clock.UtcNow.AddDays(days);

    private decimal OnHand(Guid item) => Store.Balances.Single(b => b.ProductId == item).OnHand.Value;

    [Fact]
    public async Task One_delivery_with_two_dates_shows_only_the_near_one_as_expiring_soon()
    {
        var item = await SetUpAsync();
        await DeliverAsync(item, (5, NextWeek), (20, March), (2, null));

        var list = await Expiry.SoonAsync();

        list.WarnDays.ShouldBe(30);
        var row = list.Rows.ShouldHaveSingleItem();
        (row.Name, row.Left, row.DaysLeft, row.ExpiresOn, row.IsExpired).ShouldBe(("Shampoo", 5m, 7, NextWeek, false));
        var all = await Expiry.OfItemAsync(item);
        all.Rows.Select(r => (r.ExpiresOn, r.Left)).ShouldBe([(NextWeek, 5m), (March, 20m)]);
        all.Undated.ShouldBe(2m);
        Store.Outbox.Count(o => o.EventType == InventoryEvents.ExpirySaved).ShouldBe(2);
    }

    [Fact]
    public async Task A_date_that_is_not_in_the_future_is_refused_on_a_delivery()
    {
        var item = await SetUpAsync();
        (await Should.ThrowAsync<ValidationException>(() => DeliverAsync(item, (5, new DateOnly(2026, 12, 12))))).Message.ShouldContain("not in the future");
        Store.Movements.ShouldBeEmpty();
        Store.Expiries.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_cashier_is_asked_only_when_an_expired_pack_can_still_be_there()
    {
        var item = await SetUpAsync();
        await DeliverAsync(item, (5, NextWeek), (20, March));
        (await Expiry.CheckSaleAsync(item)).ShouldBeNull();

        await CorrectAsync(item, 2, AdjustmentReason.Other);
        Pass(8);
        await _app.Get<SignInHandler>().SignOutAsync();
        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", "975310"); // no right to see or change the stock
        var found = (await Expiry.CheckSaleAsync(item)).ShouldNotBeNull();
        (found.Name, found.Left, found.ExpiredOn).ShouldBe(("Shampoo", 3m, NextWeek));
        await Should.ThrowAsync<Exception>(() => Expiry.TakeOutAsync(new TakeOutExpiryCommand(Store.Expiries[0].Id, 3)));
    }

    [Fact]
    public async Task Taking_out_what_was_found_closes_the_date_and_posts_one_adjustment()
    {
        var item = await SetUpAsync();
        await DeliverAsync(item, (5, NextWeek), (20, March));
        Pass(8);
        var row = (await Expiry.SoonAsync()).Rows.Single();
        row.IsExpired.ShouldBeTrue();

        (await Expiry.TakeOutAsync(new TakeOutExpiryCommand(row.Id, 4)))!.ShouldStartWith("ADJ-");

        OnHand(item).ShouldBe(21m);
        Store.Movements.Single(m => m.Type == StockMovementType.AdjustmentOut).Reason.ShouldBe(AdjustmentReason.Expired);
        (await Expiry.SoonAsync()).Rows.ShouldBeEmpty();
        (await Expiry.CheckSaleAsync(item)).ShouldBeNull();
        (await Expiry.OfItemAsync(item)).ShouldSatisfyAllConditions(x => x.Rows.Single().Left.ShouldBe(20m), x => x.Undated.ShouldBe(1m));
        (await Should.ThrowAsync<ValidationException>(() => Expiry.TakeOutAsync(new TakeOutExpiryCommand(row.Id, 4)))).Message.ShouldContain("already");
    }

    [Fact]
    public async Task None_left_changes_no_stock()
    {
        var item = await SetUpAsync();
        await DeliverAsync(item, (5, NextWeek));
        (await Expiry.TakeOutAsync(new TakeOutExpiryCommand(Store.Expiries[0].Id, 0))).ShouldBeNull();
        OnHand(item).ShouldBe(5m);
        Store.Expiries[0].IsOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task Correct_stock_with_the_reason_Expired_takes_the_oldest_date_and_keeps_the_rest_of_it()
    {
        var item = await SetUpAsync();
        await DeliverAsync(item, (5, NextWeek), (20, March));
        Pass(8);
        await CorrectAsync(item, 2, AdjustmentReason.Expired);
        (await Expiry.SoonAsync()).Rows.ShouldHaveSingleItem().Left.ShouldBe(3m);
        await CorrectAsync(item, 3, AdjustmentReason.Expired);
        (await Expiry.SoonAsync()).Rows.ShouldBeEmpty();
        (await Expiry.OfItemAsync(item)).Rows.Single().Left.ShouldBe(20m);
    }

    [Fact]
    public async Task A_reversed_delivery_takes_its_dates_with_it()
    {
        var item = await SetUpAsync();
        var delivery = await DeliverAsync(item, (5, NextWeek));
        await Inventory.ReverseAsync(new ReverseStockDocumentCommand(delivery.DocumentId));
        Store.Expiries.ShouldHaveSingleItem().IsOpen.ShouldBeFalse();
        (await Expiry.SoonAsync()).Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task Stock_already_there_gets_a_date_also_a_past_one_but_not_more_than_has_none()
    {
        var item = await SetUpAsync();
        await DeliverAsync(item, (10, null));
        await Expiry.AddAsync(new AddExpiryCommand(item, 4, new DateOnly(2026, 11, 30)));
        (await Should.ThrowAsync<ValidationException>(() => Expiry.AddAsync(new AddExpiryCommand(item, 7, March)))).Message.ShouldContain("Only 6");
        (await Expiry.CheckSaleAsync(item)).ShouldNotBeNull().Left.ShouldBe(4m);

        await Expiry.RemoveAsync(new RemoveExpiryCommand(Store.Expiries[0].Id)); // a wrong date
        (await Expiry.OfItemAsync(item)).ShouldSatisfyAllConditions(x => x.Rows.ShouldBeEmpty(), x => x.Undated.ShouldBe(10m));
        OnHand(item).ShouldBe(10m);
    }

    [Fact]
    public async Task The_days_of_warning_can_be_changed()
    {
        var item = await SetUpAsync();
        await DeliverAsync(item, (5, March));
        (await Expiry.SoonAsync()).Rows.ShouldBeEmpty();
        await Expiry.SetWarnDaysAsync(new SetExpiryWarningCommand(120));
        (await Expiry.SoonAsync()).ShouldSatisfyAllConditions(x => x.WarnDays.ShouldBe(120), x => x.Rows.Count.ShouldBe(1));
        await Should.ThrowAsync<ValidationException>(() => Expiry.SetWarnDaysAsync(new SetExpiryWarningCommand(0)));
    }
}
