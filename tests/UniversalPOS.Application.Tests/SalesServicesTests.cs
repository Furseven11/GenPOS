using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.EServices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.EServices;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 08d: e-wallet cash-in/out, bank transfer, load and bills services.</summary>
public sealed partial class SalesTests
{
    private ServiceHandler EServices => _app.Get<ServiceHandler>();

    private static RecordServiceCommand Service(string provider, decimal amount, decimal? fee = null, bool received = false, Guid? approval = null) =>
        new(provider, "0917 123 4567", null, amount, fee, "REF123456", received, approval);

    [Fact]
    public async Task Cash_in_takes_the_principal_as_service_cash_and_sells_only_the_fee()
    {
        await SetUpCashAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(1000));

        var quote = await EServices.QuoteAsync("GCASH-IN", 1000m);
        quote.Fee.ShouldBe(20m);
        quote.Collect.ShouldBe(1020m);

        var result = await EServices.RecordAsync(Service("GCASH-IN", 1000m), PaperWidth.Mm80);

        result.Number.ShouldStartWith("SVC-");
        result.Collect.ShouldBe(1020m);
        result.FeeSaleId.ShouldNotBeNull();
        var tx = Store.ServiceTransactions.Single();
        tx.AccountLast4.ShouldBe("4567");
        tx.AccountProtected.ShouldNotBe("0917 123 4567");
        var sale = Store.Sales.Single();
        sale.Total.Amount.ShouldBe(20m);
        sale.Lines.Single().Sku.ShouldBe(ServiceHandler.FeeSku);
        Store.CashMovements.Single(m => m.Kind == CashMovementKind.ServiceIn).Amount.Amount.ShouldBe(1000m);
        (await Shifts.GetStatusAsync()).Open!.Expected.ShouldBe(2020m);
        (await EServices.ListWalletsAsync()).Single(w => w.Code == "GCASH").Balance.ShouldBe(-1000m);
        var slipText = string.Join('\n', result.Slip.Lines.OfType<ReceiptColumnsLine>().Select(l => l.Left + " " + l.Right));
        slipText.ShouldContain("•••• 4567");
        slipText.ShouldNotContain("0917");

        var count = new CountInput(null, 2020m);
        await Shifts.CloseAsync(new CloseShiftCommand(count, null), PaperWidth.Mm80);
        var x = Store.Readings.Single();
        x.NetSales.Amount.ShouldBe(20m);
        x.Text.ShouldContain("Services cash in");
    }

    [Fact]
    public async Task Cash_out_needs_the_wallet_tick_deducts_the_fee_and_respects_the_drawer()
    {
        await SetUpCashAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(500));

        (await Should.ThrowAsync<ValidationException>(() => EServices.RecordAsync(Service("GCASH-OUT", 1000m), PaperWidth.Mm80)))
            .Message.ShouldContain("wallet");
        (await Should.ThrowAsync<ValidationException>(() => EServices.RecordAsync(Service("GCASH-OUT", 1000m, received: true), PaperWidth.Mm80)))
            .Message.ShouldContain("drawer");

        var result = await EServices.RecordAsync(Service("GCASH-OUT", 400m, received: true), PaperWidth.Mm80);

        result.Fee.ShouldBe(10m);
        result.Give.ShouldBe(390m);
        result.Collect.ShouldBe(0m);
        Store.CashMovements.Single(m => m.Kind == CashMovementKind.ServiceOut).Amount.Amount.ShouldBe(-400m);
        (await Shifts.GetStatusAsync()).Open!.Expected.ShouldBe(110m);
        (await EServices.ListWalletsAsync()).Single(w => w.Code == "GCASH").Balance.ShouldBe(400m);
    }

    [Fact]
    public async Task Voiding_a_service_puts_back_drawer_wallet_and_voids_the_fee_sale()
    {
        await SetUpCashAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        var result = await EServices.RecordAsync(Service("MERALCO", 1500m), PaperWidth.Mm80);
        result.Fee.ShouldBe(15m);

        (await Should.ThrowAsync<ApprovalRequiredException>(() => EServices.VoidAsync(new VoidServiceCommand(result.Id, "Wrong account"))))
            .Permission.ShouldBe(Permissions.ServicesVoid);
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.ServicesVoid, "mara", ManagerPin);
        await EServices.VoidAsync(new VoidServiceCommand(result.Id, "Wrong account", grant.Id));

        Store.ServiceTransactions.Single().Status.ShouldBe(ServiceTransactionStatus.Voided);
        Store.Sales.Single().Status.ShouldBe(SaleStatus.Voided);
        (await Shifts.GetStatusAsync()).Open!.Expected.ShouldBe(1000m);
        (await EServices.ListWalletsAsync()).Single(w => w.Code == "BILLS").Balance.ShouldBe(0m);
        Store.ServiceWalletEntries.Select(e => e.Type).ShouldBe([ServiceWalletEntryType.Service, ServiceWalletEntryType.ServiceVoid]);
        var list = await EServices.ListAsync(new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 12));
        list.Count.ShouldBe(0);
        list.Rows.Single().Status.ShouldBe(ServiceTransactionStatus.Voided);
    }

    [Fact]
    public async Task A_cashier_needs_a_manager_to_charge_less_than_the_fee_table()
    {
        await SetUpCashAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await Shifts.OpenAsync(new OpenShiftCommand(1000));

        (await Should.ThrowAsync<ApprovalRequiredException>(() => EServices.RecordAsync(Service("MAYA-IN", 500m, fee: 5m), PaperWidth.Mm80)))
            .Permission.ShouldBe(Permissions.ServicesManage);
        await EServices.RecordAsync(Service("MAYA-IN", 500m, fee: 15m), PaperWidth.Mm80);
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.ServicesManage, "mara", ManagerPin);
        var cheap = await EServices.RecordAsync(Service("MAYA-IN", 500m, fee: 0m, approval: grant.Id), PaperWidth.Mm80);

        cheap.FeeSaleId.ShouldBeNull();
        Store.Sales.Single().Total.Amount.ShouldBe(15m);
        Store.ServiceTransactions.Last().ApprovedBy.ShouldNotBeNull();
    }

    [Fact]
    public async Task Load_earns_the_commission_on_the_wallet_and_wallets_can_be_topped_up_and_reconciled()
    {
        await SetUpCashAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        var s = ServiceSettings.Default;
        await EServices.SaveSettingsAsync(new SaveServiceSettingsCommand(s with
        {
            Providers = s.Providers.Select(p => p.Code == "GLOBE" ? p with { CommissionPercent = 5m } : p).ToList(),
        }));

        var slip = await EServices.MoveWalletAsync(new WalletMoveCommand("LOAD", true, 300m, ServiceFloatSource.Drawer, null), PaperWidth.Mm80);
        slip.ShouldNotBeNull();
        Store.CashMovements.Single(m => m.Kind == CashMovementKind.CashOut).Reason.ShouldBe(CashReason.ServiceFloat);

        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        var load = await EServices.RecordAsync(new RecordServiceCommand("GLOBE", "09171234567", null, 100m, null, null), PaperWidth.Mm80);

        load.Fee.ShouldBe(0m);
        load.Collect.ShouldBe(100m);
        Store.ServiceTransactions.Single().Commission.Amount.ShouldBe(5m);
        (await EServices.ListWalletsAsync()).Single(w => w.Code == "LOAD").Balance.ShouldBe(205m);
        (await Shifts.GetStatusAsync()).Open!.Expected.ShouldBe(800m);

        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        (await EServices.ReconcileAsync(new ReconcileWalletCommand("LOAD", 200m, "App shows less"))).ShouldBe(-5m);
        (await EServices.ListWalletsAsync()).Single(w => w.Code == "LOAD").Balance.ShouldBe(200m);
        (await EServices.ListWalletEntriesAsync("LOAD")).Select(e => e.Type)
            .ShouldBe([ServiceWalletEntryType.Adjustment, ServiceWalletEntryType.Service, ServiceWalletEntryType.TopUp]);

        var income = await _app.Get<ReportsHandler>().RunAsync(ReportKind.ServicesIncome, new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 12));
        income.Totals![6].ShouldBe("5.00");
    }

    [Fact]
    public async Task Services_refuse_a_missing_number_reference_or_unknown_provider()
    {
        await SetUpCashAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(1000));

        await Should.ThrowAsync<ValidationException>(() => EServices.RecordAsync(Service("NOPE", 100m), PaperWidth.Mm80));
        await Should.ThrowAsync<ValidationException>(() =>
            EServices.RecordAsync(new RecordServiceCommand("GCASH-IN", " ", null, 100m, null, "REF"), PaperWidth.Mm80));
        await Should.ThrowAsync<ValidationException>(() =>
            EServices.RecordAsync(new RecordServiceCommand("GCASH-IN", "09171234567", null, 100m, null, null), PaperWidth.Mm80));
        Store.ServiceTransactions.ShouldBeEmpty();
        Store.CashMovements.ShouldBeEmpty();
    }
}
