using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Expenses;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Reports;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Expenses;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 08: suppliers, payables, purchase orders, expenses, dashboard and BIR reports.</summary>
public sealed partial class SalesTests
{
    private SupplierHandler SupplierBook => _app.Get<SupplierHandler>();

    private InventoryHandler Inventory => _app.Get<InventoryHandler>();

    private async Task<Guid> SupplierAsync(string name = "NFA Trading", int? terms = 30) =>
        await SupplierBook.AddAsync(new AddSupplierCommand(null, new SupplierInput(name, "Mang Ben", "0917", null, null, terms, null)));

    private async Task<EditStockDocumentResult> DeliverFromAsync(Guid supplierId, Guid productId, decimal qty, decimal cost,
        SupplierPaymentInput? payment = null, Guid? orderId = null) =>
        await Inventory.SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, null, "SI-1", null, null,
            [new StockLineInput(productId, Unit("PC"), qty, cost)], Post: true, SupplierId: supplierId, PurchaseOrderId: orderId, Payment: payment));

    [Fact]
    public async Task A_delivery_on_terms_becomes_a_payable_and_paying_from_the_drawer_takes_cash_out()
    {
        await SetUpCashAsync();
        var coke = await CokeAsync();
        var supplier = await SupplierAsync();
        (await SupplierAsync("Other")).ShouldNotBe(supplier);
        Store.Suppliers.Select(s => s.Code).ShouldBe(["S0001", "S0002"]);

        await DeliverFromAsync(supplier, coke, 24, 80m);

        var delivery = Store.SupplierTransactions.Single();
        delivery.Type.ShouldBe(SupplierTransactionType.Delivery);
        delivery.Amount.Amount.ShouldBe(1920m);
        delivery.DueDate.ShouldBe(new DateOnly(2026, 12, 12).AddDays(30));
        Store.StockDocuments.Last().Supplier.ShouldBe("NFA Trading");
        (await SupplierBook.SummaryAsync()).TotalOwed.ShouldBe(1920m);

        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        await Should.ThrowAsync<ValidationException>(() =>
            SupplierBook.PayAsync(new PaySupplierCommand(supplier, 1500m, new SupplierPaymentInput("CASH", true, null), null), PaperWidth.Mm80));
        Store.CashMovements.ShouldBeEmpty();

        var (result, slip) = await SupplierBook.PayAsync(new PaySupplierCommand(supplier, 700m, new SupplierPaymentInput("CASH", true, null), null),
            PaperWidth.Mm80);

        result.Balance.ShouldBe(1220m);
        result.Number.ShouldStartWith("SPY-");
        slip.ShouldNotBeNull();
        var move = Store.CashMovements.Single();
        move.Reason.ShouldBe(CashReason.SupplierPayment);
        move.Amount.Amount.ShouldBe(-700m);
        Store.SupplierTransactions.Last().CashMovementId.ShouldBe(move.Id);
        (await Shifts.GetStatusAsync()).Open!.Expected.ShouldBe(300m);
        (await SupplierBook.GetAsync(supplier)).Balance.ShouldBe(1220m);
    }

    [Fact]
    public async Task A_delivery_paid_now_by_gcash_owes_nothing_and_needs_no_drawer()
    {
        await SetUpCashAsync();
        var coke = await CokeAsync();
        var supplier = await SupplierAsync(terms: null);

        await DeliverFromAsync(supplier, coke, 10, 75m, new SupplierPaymentInput("GCASH", false, "REF-55"));

        Store.SupplierTransactions.Select(t => t.Type).ShouldBe([SupplierTransactionType.Delivery, SupplierTransactionType.Payment]);
        (await SupplierBook.SummaryAsync()).TotalOwed.ShouldBe(0m);
        Store.CashMovements.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_cashier_can_not_pay_a_supplier_without_a_manager()
    {
        await SetUpCashAsync();
        var coke = await CokeAsync();
        var supplier = await SupplierAsync();
        await DeliverFromAsync(supplier, coke, 10, 80m);
        await SignIn.SignInWithPinAsync("carl", CashierPin);

        var ex = await Should.ThrowAsync<ApprovalRequiredException>(() =>
            SupplierBook.PayAsync(new PaySupplierCommand(supplier, 100m, new SupplierPaymentInput("GCASH", false, "R"), null), PaperWidth.Mm80));
        ex.Permission.ShouldBe(Permissions.SuppliersPay);
    }

    [Fact]
    public async Task A_purchase_order_is_received_in_parts()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        var supplier = await SupplierAsync();
        var orders = _app.Get<PurchaseOrderHandler>();
        var orderId = await orders.SaveAsync(new SavePurchaseOrderCommand(null, supplier, null, null,
            [new PurchaseOrderLineInput(coke, Unit("PC"), 48, 80m)], MarkOrdered: true));
        (await orders.GetAsync(orderId)).Status.ShouldBe(PurchaseOrderStatus.Ordered);

        var draft = await orders.StartDeliveryAsync(orderId);
        Store.StockDocuments.Single(d => d.Id == draft).PurchaseOrderId.ShouldBe(orderId);
        await Inventory.SaveDraftAsync(new SaveStockDocumentCommand(draft, null, "SI-7", null, null, [new StockLineInput(coke, Unit("PC"), 20, 80m)],
            SupplierId: supplier, PurchaseOrderId: orderId));
        await Inventory.PostAsync(new PostStockDocumentCommand(draft));
        (await orders.GetAsync(orderId)).Status.ShouldBe(PurchaseOrderStatus.PartlyReceived);

        var rest = await orders.StartDeliveryAsync(orderId);
        Store.StockDocuments.Single(d => d.Id == rest).Lines.Single().Quantity.Value.ShouldBe(28m);
        await Inventory.PostAsync(new PostStockDocumentCommand(rest));

        (await orders.GetAsync(orderId)).Status.ShouldBe(PurchaseOrderStatus.Received);
        OnHand(coke).ShouldBe(10m + 48m);
        (await SupplierBook.SummaryAsync()).TotalOwed.ShouldBe(48m * 80m);
    }

    [Fact]
    public async Task A_drawer_expense_takes_cash_out_and_only_managers_record_expenses()
    {
        await SetUpCashAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        var expenses = _app.Get<ExpenseHandler>();

        var result = await expenses.RecordAsync(new RecordExpenseCommand(null, "TRANSPORT", "Tricycle to the market", 60m, ExpensePaidFrom.Drawer,
            null, null, null), PaperWidth.Mm80);
        await expenses.RecordAsync(new RecordExpenseCommand(new DateOnly(2026, 12, 10), "UTILITIES", "Electricity", 2500m, ExpensePaidFrom.Outside,
            "Bank transfer", "MERALCO-11", null), PaperWidth.Mm80);

        result.CashSlipNumber.ShouldNotBeNull();
        Store.CashMovements.Single().Reason.ShouldBe(CashReason.Expense);
        (await Shifts.GetStatusAsync()).Open!.Expected.ShouldBe(940m);
        var list = await expenses.ListAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 12));
        list.Total.ShouldBe(2560m);
        list.Uncategorised.ShouldBeEmpty();

        await expenses.VoidAsync(new VoidExpenseCommand(Store.Expenses.Single(e => e.PaidFrom == ExpensePaidFrom.Outside).Id, "Duplicate"));
        (await expenses.ListAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 12))).Total.ShouldBe(60m);

        await SignIn.SignInWithPinAsync("carl", CashierPin);
        (await Should.ThrowAsync<ApprovalRequiredException>(() => expenses.RecordAsync(new RecordExpenseCommand(null, "MISC", "Ice", 20m,
            ExpensePaidFrom.Outside, "Cash", null, null), PaperWidth.Mm80))).Permission.ShouldBe(Permissions.ExpensesRecord);
    }

    [Fact]
    public async Task The_dashboard_shows_profit_to_the_owner_only()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 2)), [Cash(224)]));
        var reports = _app.Get<ReportsHandler>();
        var (from, to) = await reports.ResolveAsync(ReportPeriod.Today);

        var owner = await reports.DashboardAsync(from, to);
        owner.ShowsProfit.ShouldBeTrue();
        owner.SalesCount.ShouldBe(1);
        owner.NetSales.ShouldBe(200m);
        owner.Cogs.ShouldBe(160m);
        owner.GrossProfit.ShouldBe(40m);
        owner.Days.Single().Sales.ShouldBe(200m);

        await SignIn.SignInWithPinAsync("mara", ManagerPin);
        var manager = await reports.DashboardAsync(from, to);
        manager.ShowsProfit.ShouldBeFalse();
        manager.NetSales.ShouldBe(200m);
        manager.GrossProfit.ShouldBeNull();
        manager.TopProducts.Single().Profit.ShouldBeNull();
        (await Should.ThrowAsync<ApprovalRequiredException>(() => reports.RunAsync(ReportKind.ProfitByProduct, from, to)))
            .Permission.ShouldBe(Permissions.ReportsProfit);
        (await reports.RunAsync(ReportKind.SalesByProduct, from, to)).Rows.Single()[0].ShouldContain("Coke");

        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await Should.ThrowAsync<ApprovalRequiredException>(() => reports.DashboardAsync(from, to));
    }

    [Fact]
    public async Task The_monthly_export_of_a_month_without_sales_still_has_every_day()
    {
        await SetUpAsync();
        var bir = _app.Get<BirReportsHandler>();

        var file = await bir.MonthlyExportAsync(2026, 11);

        file.FileName.ShouldBe("monthly-sales-2026-11.csv");
        file.Count.ShouldBe(30);
        var lines = file.Content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines.Length.ShouldBe(32); // header + 30 days + total
        lines[1].ShouldStartWith("NOT REGISTERED,2026-11-01");
        lines[^1].ShouldContain("Total");
        Store.Audit.ShouldContain(a => a.Action == "monthly_sales.exported");
        await Should.ThrowAsync<ValidationException>(() => bir.MonthlyAsync(2027, 2));
    }

    [Fact]
    public async Task The_bir_sales_summary_matches_the_sales()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]));
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 2)), [Cash(224)]));
        var day = new DateOnly(2026, 12, 12);

        var table = await _app.Get<BirReportsHandler>().RunAsync(BirReportKind.SalesSummaryByTax, day, day);

        var row = table.Rows.Single();
        row[1].ShouldBe("2");
        row[table.Columns.ToList().IndexOf("Vatable sales")].ShouldBe("300.00");
        row[table.Columns.ToList().IndexOf("VAT")].ShouldBe("36.00");
        row[table.Columns.ToList().IndexOf("Total sales")].ShouldBe("336.00");

        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await Should.ThrowAsync<ApprovalRequiredException>(() => _app.Get<BirReportsHandler>().RunAsync(BirReportKind.Voids, day, day));
    }
}
