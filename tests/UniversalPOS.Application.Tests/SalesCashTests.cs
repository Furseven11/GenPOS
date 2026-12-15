using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 07: shifts, drawer movements, cash count, X- and Z-readings.</summary>
public sealed partial class SalesTests
{
    private ShiftHandler Shifts => _app.Get<ShiftHandler>();

    private ReadingHandler Readings => _app.Get<ReadingHandler>();

    private async Task SetUpCashAsync()
    {
        await SetUpAsync();
        Store.CashSettingsValue = CashSettings.Default;
    }

    [Fact]
    public async Task Selling_needs_an_open_shift_and_every_peso_lands_in_the_expected_cash()
    {
        await SetUpCashAsync();
        var coke = await CokeAsync();
        var cart = Cart(new CartLineInput(coke, Unit("PC"), 1));
        (await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(cart, [Cash(112)]))))
            .Message.ShouldContain("Open a shift");

        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [Cash(200)]));
        await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("GCASH", 112, "REF1")]));
        var third = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 2)), [Cash(224)]));
        await Returns.ReturnAsync(new ReturnSaleCommand(third.SaleId, [new ReturnLineInput(1, 1)], "CASH", "Dented can"));
        await Shifts.CashMoveAsync(new CashMoveCommand(false, CashReason.Pickup, 300, null), PaperWidth.Mm80);
        await Shifts.CashMoveAsync(new CashMoveCommand(true, CashReason.ChangeFund, 50, null), PaperWidth.Mm80);

        var status = await Shifts.GetStatusAsync();
        status.Open!.Expected.ShouldBe(1000 + 112 + 224 - 112 - 300 + 50);
        status.Open.SalesCount.ShouldBe(3);
        status.Open.CashMoves.Count.ShouldBe(2);
        Store.Journal.Select(j => j.DocumentType).ShouldContain(DocumentTypes.CashOut);
    }

    [Fact]
    public async Task Closing_with_a_short_count_needs_a_reason_and_stores_the_x_reading()
    {
        await SetUpCashAsync();
        var coke = await CokeAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(500)]));

        var count = new CountInput([new CashCountLine(1000, 1), new CashCountLine(50, 1), new CashCountLine(20, 2), new CashCountLine(1, 2)], null);
        var preview = await Shifts.PreviewCloseAsync(count);
        preview.Expected.ShouldBe(1112m);
        preview.OverShort.ShouldBe(-20m);
        preview.NeedsReason.ShouldBeTrue();
        preview.NeedsManager.ShouldBeFalse();
        await Should.ThrowAsync<ValidationException>(() => Shifts.CloseAsync(new CloseShiftCommand(count, null), PaperWidth.Mm80));

        var closed = await Shifts.CloseAsync(new CloseShiftCommand(count, "Gave too much change"), PaperWidth.Mm80);

        closed.OverShort.ShouldBe(-20m);
        var x = Store.Readings.Single();
        x.Type.ShouldBe(ReadingType.X);
        x.NetSales.Amount.ShouldBe(112m);
        x.Text.ShouldContain("X-READING");
        x.Text.ShouldContain("SHORT");
        Store.Journal.Last().DocumentType.ShouldBe(DocumentTypes.XReading);
        (await Shifts.GetStatusAsync()).Open.ShouldBeNull();
    }

    [Fact]
    public async Task A_cashier_needs_a_manager_for_cash_out_no_sale_and_a_big_over_short()
    {
        await SetUpCashAsync();
        var coke = await CokeAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]));

        (await Should.ThrowAsync<ApprovalRequiredException>(() => Shifts.CashMoveAsync(new CashMoveCommand(false, CashReason.Pickup, 500, null),
            PaperWidth.Mm80))).Permission.ShouldBe(Permissions.CashOut);
        (await Should.ThrowAsync<ApprovalRequiredException>(() => Shifts.NoSaleAsync(new NoSaleCommand("Change for a customer"),
            PaperWidth.Mm80))).Permission.ShouldBe(Permissions.CashNoSale);
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.CashNoSale, "mara", ManagerPin);
        var slip = await Shifts.NoSaleAsync(new NoSaleCommand("Change for a customer", grant.Id), PaperWidth.Mm80);
        slip.Number.ShouldStartWith("CS-");
        Store.CashMovements.Single(m => m.Kind == CashMovementKind.NoSale).ApprovedBy.ShouldNotBeNull();

        var count = new CountInput(null, 900m);
        (await Shifts.PreviewCloseAsync(count)).NeedsManager.ShouldBeTrue();
        (await Should.ThrowAsync<ApprovalRequiredException>(() => Shifts.CloseAsync(new CloseShiftCommand(count, "Unknown"), PaperWidth.Mm80)))
            .Permission.ShouldBe(Permissions.CashVarianceOverLimit);
        var close = await _app.Get<ApprovalService>().ApproveAsync(Permissions.CashVarianceOverLimit, "mara", ManagerPin);
        (await Shifts.CloseAsync(new CloseShiftCommand(count, "Unknown", close.Id), PaperWidth.Mm80)).OverShort.ShouldBe(-212m);
    }

    [Fact]
    public async Task Cash_out_can_not_take_more_than_the_drawer_holds()
    {
        await SetUpCashAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(500));
        await Should.ThrowAsync<ValidationException>(() => Shifts.CashMoveAsync(new CashMoveCommand(false, CashReason.Pickup, 600, null),
            PaperWidth.Mm80));
    }

    [Fact]
    public async Task The_z_reading_needs_closed_shifts_counts_once_a_day_and_carries_the_grand_total()
    {
        await SetUpCashAsync();
        var coke = await CokeAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        var first = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]));
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 2)), [Cash(224)]));
        await Checkout.VoidAsync(new VoidSaleCommand(first.SaleId, "Wrong item"));

        (await Readings.CheckZAsync()).Blocked!.ShouldContain("still open");
        await Should.ThrowAsync<ValidationException>(() => Readings.TakeZAsync(PaperWidth.Mm80));
        await Shifts.CloseAsync(new CloseShiftCommand(new CountInput(null, 1224m), null), PaperWidth.Mm80);

        var z = await Readings.TakeZAsync(PaperWidth.Mm80);

        z.ZCounter.ShouldBe(1);
        z.NetSales.ShouldBe(336m);
        z.PresentGrandTotal.ShouldBe(336m);
        var reading = Store.Readings.Single(r => r.Type == ReadingType.Z);
        reading.PreviousGrandTotal.Amount.ShouldBe(0m);
        reading.FromSequence.ShouldBe(1);
        reading.ToSequence.ShouldBe(3);
        reading.Text.ShouldContain("Z-READING");
        reading.Text.ShouldContain("Voids");
        Store.CashSessions.Single().ZReadingId.ShouldBe(reading.Id);
        (await Readings.CheckZAsync()).CanTake.ShouldBeFalse();

        // Next day: a new shift and sale; the Z-counter goes on and the grand total carries over.
        _app.Clock.Advance(TimeSpan.FromDays(1));
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]));
        await Shifts.CloseAsync(new CloseShiftCommand(new CountInput(null, 1112m), null), PaperWidth.Mm80);
        var second = await Readings.TakeZAsync(PaperWidth.Mm80);
        second.ZCounter.ShouldBe(2);
        second.PresentGrandTotal.ShouldBe(448m);
        Store.Readings.Single(r => r.ZCounter == 2).PreviousGrandTotal.Amount.ShouldBe(336m);
        Store.Readings.Single(r => r.ZCounter == 2).FromSequence.ShouldBe(4);
    }

    [Fact]
    public async Task A_missed_z_is_reminded_and_reprints_are_marked()
    {
        await SetUpCashAsync();
        var coke = await CokeAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]));
        (await Shifts.GetStatusAsync()).MissedZ.ShouldBeNull();
        var x = await Shifts.XReadingAsync(PaperWidth.Mm80);
        string.Join('\n', ReceiptBuilder.ToText(x)).ShouldContain("SO FAR");
        var closed = await Shifts.CloseAsync(new CloseShiftCommand(new CountInput(null, 1112m), null), PaperWidth.Mm80);

        _app.Clock.Advance(TimeSpan.FromDays(1));
        (await Shifts.GetStatusAsync()).MissedZ!.ShouldContain("No Z-reading yet");

        var reprint = await Readings.GetDocumentAsync(closed.ReadingId, PaperWidth.Mm58, reprint: true);
        string.Join('\n', ReceiptBuilder.ToText(reprint)).ShouldContain("REPRINT");
        Store.Journal.Last().DocumentType.ShouldBe(DocumentTypes.Reprint);
        (await Readings.ListAsync(DateOnly.FromDateTime(_app.Clock.UtcNow.UtcDateTime.AddDays(-2)), DateOnly.FromDateTime(_app.Clock.UtcNow.UtcDateTime)))
            .Single().Type.ShouldBe(ReadingType.X);
        Store.Audit.Select(a => a.Action).ShouldContain("cash.shift_closed");
    }

    [Fact]
    public async Task Utang_payments_in_cash_count_in_the_drawer()
    {
        await SetUpCashAsync();
        var customer = await _app.Get<Customers.CustomerHandler>().AddAsync(new Customers.AddCustomerCommand(null, "Juan", null, null, null, 5000));
        await Shifts.OpenAsync(new OpenShiftCommand(0));
        await _app.Get<Customers.CustomerPaymentHandler>().TakePaymentAsync(new Customers.TakePaymentCommand(customer, 300, "CASH", 300));
        (await Shifts.GetStatusAsync()).Open!.Expected.ShouldBe(300m);
        Store.CashMovements.Single().Kind.ShouldBe(CashMovementKind.Payment);
    }
}
