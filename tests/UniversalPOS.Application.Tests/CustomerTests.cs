using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

public sealed class CustomerTests : IDisposable
{
    private const string OwnerPin = "135790";
    private const string ManagerPin = "246801";
    private const string CashierPin = "975310";

    private readonly TestApp _app = new();
    private Guid _rice;

    private FakeStore Store => _app.Store;
    private SignInHandler SignIn => _app.Get<SignInHandler>();
    private CustomerHandler Customers => _app.Get<CustomerHandler>();
    private CustomerPaymentHandler Payments => _app.Get<CustomerPaymentHandler>();
    private CheckoutHandler Checkout => _app.Get<CheckoutHandler>();

    public void Dispose() => _app.Dispose();

    private Guid Unit(string code) => Store.Units.Single(u => u.Code == code).Id;

    private async Task SetUpAsync()
    {
        var business = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        var users = _app.Get<UserManagementHandler>();
        await users.CreateAsync(new CreateUserCommand("mara", "Mara Manager", ManagerPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Manager).Id, business.BranchId)]));
        await users.CreateAsync(new CreateUserCommand("carl", "Carl Cashier", CashierPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
        _rice = await _app.Get<ProductManagementHandler>().CreateAsync(new CreateProductCommand("RICE", "Sinandomeng", null, ProductType.Stock,
            Unit("KG"), Store.TaxCategories.Single(t => t.Code == DefaultTaxCategories.VatExempt).Id, null, null, false, null, 50m));
        await _app.Get<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "Supplier", null, null, null,
            [new StockLineInput(_rice, Unit("KG"), 1000, 40m)], Post: true));
    }

    private CartInput RiceCart(decimal kilos, Guid? customerId) =>
        new(PriceMode.Auto, [new CartLineInput(_rice, Unit("KG"), kilos)], CustomerId: customerId);

    private static TenderInput Charge(decimal amount) => new(PaymentMethodSetting.AccountCode, amount);

    private Task<Guid> AddJuanAsync(decimal limit = 5000) =>
        Customers.AddAsync(new AddCustomerCommand(null, "Juan Dela Cruz", "0917 000 0000", null, null, limit));

    private Task SignInAsCashier() => SignIn.SignInWithPinAsync("carl", CashierPin);

    [Fact]
    public async Task Codes_are_given_in_order_and_cashiers_may_add_only_cash_only_customers()
    {
        await SetUpAsync();
        var first = await AddJuanAsync();
        var second = await Customers.AddAsync(new AddCustomerCommand(null, "Maria Santos", null, null, null));

        Store.Customers.Single(c => c.Id == first).Code.ShouldBe("C0001");
        Store.Customers.Single(c => c.Id == second).Code.ShouldBe("C0002");
        Store.Outbox.ShouldContain(o => o.EventType == CustomerEvents.CustomerSaved && o.AggregateId == second);

        await SignInAsCashier();
        var walkIn = await Customers.AddAsync(new AddCustomerCommand(null, "Pedro", "0918", null, null));
        Store.Customers.Single(c => c.Id == walkIn).CreditLimit.Amount.ShouldBe(0m);
        await Should.ThrowAsync<ApprovalRequiredException>(() =>
            Customers.AddAsync(new AddCustomerCommand(null, "Rosa", null, null, null, CreditLimit: 1000)));
        await Should.ThrowAsync<ValidationException>(() => Customers.AddAsync(new AddCustomerCommand(null, "Pedro", "0918", null, null)));
    }

    [Fact]
    public async Task Credit_sale_with_downpayment_writes_the_charge_with_the_sale_and_prints_the_balance()
    {
        await SetUpAsync();
        var juan = await AddJuanAsync();
        await SignInAsCashier();
        Store.Outbox.Clear();

        // 60 KG × ₱50 = ₱3,000: ₱500 cash down, ₱2,500 on account.
        var result = await Checkout.CompleteAsync(new CompleteSaleCommand(RiceCart(60, juan), [new TenderInput("CASH", 500), Charge(2500)]));

        result.Charged.ShouldBe(2500m);
        result.CustomerBalance.ShouldBe(2500m);
        var sale = Store.Sales.Single();
        sale.CustomerId.ShouldBe(juan);
        sale.CustomerName.ShouldBe("Juan Dela Cruz");
        var line = Store.CustomerTransactions.Single();
        line.Type.ShouldBe(CustomerTransactionType.Charge);
        line.ReferenceId.ShouldBe(sale.Id);
        line.BalanceAfter.Amount.ShouldBe(2500m);
        Store.CustomerAccounts.Single().Balance.Amount.ShouldBe(2500m);
        Store.Outbox.ShouldContain(o => o.EventType == CustomerEvents.TransactionPosted);
        Store.Outbox.ShouldContain(o => o.EventType == SalesEvents.SaleCompleted);

        var receipt = ReceiptBuilder.ToText(await Checkout.GetReceiptAsync(sale.Id, PaperWidth.Mm80));
        receipt.ShouldContain(l => l.StartsWith("Charged to account", StringComparison.Ordinal) && l.EndsWith("2,500.00", StringComparison.Ordinal));
        receipt.ShouldContain(l => l.StartsWith("Balance after sale", StringComparison.Ordinal) && l.EndsWith("2,500.00", StringComparison.Ordinal));
        receipt.ShouldNotContain(l => l.Contains("Official Receipt", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Charge_without_a_customer_is_refused()
    {
        await SetUpAsync();
        await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(RiceCart(2, null), [Charge(100)])));
        Store.Sales.ShouldBeEmpty();
    }

    [Fact]
    public async Task Over_the_limit_needs_a_manager_and_the_approval_is_kept_on_the_charge()
    {
        await SetUpAsync();
        var juan = await AddJuanAsync(limit: 1000);
        await SignInAsCashier();
        var command = new CompleteSaleCommand(RiceCart(30, juan), [Charge(1500)]);

        var ex = await Should.ThrowAsync<ApprovalRequiredException>(() => Checkout.CompleteAsync(command));
        ex.Permission.ShouldBe(Permissions.CustomersCreditOverLimit);
        Store.Sales.ShouldBeEmpty();

        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.CustomersCreditOverLimit, "mara", ManagerPin);
        await Checkout.CompleteAsync(command with { ApprovalId = grant.Id });

        var line = Store.CustomerTransactions.Single();
        line.ApprovedBy.ShouldBe(Store.Users.Single(u => u.Username == "mara").Id);
        line.Reason.ShouldBe("over the credit limit");
    }

    [Fact]
    public async Task New_customer_with_zero_limit_needs_a_manager_for_any_charge()
    {
        await SetUpAsync();
        var pedro = await Customers.AddAsync(new AddCustomerCommand(null, "Pedro", null, null, null));
        await SignInAsCashier();
        (await Should.ThrowAsync<ApprovalRequiredException>(() =>
            Checkout.CompleteAsync(new CompleteSaleCommand(RiceCart(1, pedro), [Charge(50)])))).Permission.ShouldBe(Permissions.CustomersCreditOverLimit);
    }

    [Fact]
    public async Task Voiding_a_credit_sale_reverses_the_charge()
    {
        await SetUpAsync();
        var juan = await AddJuanAsync();
        var sale = await Checkout.CompleteAsync(new CompleteSaleCommand(RiceCart(20, juan), [Charge(1000)]));

        await Checkout.VoidAsync(new VoidSaleCommand(sale.SaleId, "Wrong customer"));

        var lines = Store.CustomerTransactions.OrderBy(t => t.OccurredAt).ToList();
        lines.Count.ShouldBe(2);
        lines[1].Type.ShouldBe(CustomerTransactionType.ChargeReversal);
        lines[1].ReversalOfId.ShouldBe(lines[0].Id);
        lines[1].Amount.Amount.ShouldBe(-1000m);
        Store.CustomerAccounts.Single().Balance.Amount.ShouldBe(0m);
    }

    [Fact]
    public async Task Partial_payment_overpayment_advance_and_same_day_void()
    {
        await SetUpAsync();
        var juan = await AddJuanAsync();
        await Checkout.CompleteAsync(new CompleteSaleCommand(RiceCart(60, juan), [Charge(3000)]));
        await SignInAsCashier();

        await Should.ThrowAsync<ValidationException>(() => Payments.TakePaymentAsync(new TakePaymentCommand(juan, 1000, "GCASH")));
        var partial = await Payments.TakePaymentAsync(new TakePaymentCommand(juan, 1000, "GCASH", Reference: "GC123"));
        partial.Number.ShouldStartWith("PAY-");
        partial.BalanceAfter.ShouldBe(2000m);

        var over = await Payments.TakePaymentAsync(new TakePaymentCommand(juan, 2500, "CASH", Tendered: 3000));
        over.Change.ShouldBe(500m);
        over.BalanceAfter.ShouldBe(-500m);
        var details = await Customers.GetAsync(juan);
        details.Owed.ShouldBe(0m);
        details.Advance.ShouldBe(500m);
        details.Aging.Advance.ShouldBe(500m);

        var slip = ReceiptBuilder.ToText(await Payments.GetSlipAsync(over.PaymentId, PaperWidth.Mm58));
        slip.ShouldContain(l => l.Contains(CustomerDocuments.SlipTitle, StringComparison.Ordinal));
        slip.ShouldContain(l => l.StartsWith("ADVANCE", StringComparison.Ordinal) && l.EndsWith("500.00", StringComparison.Ordinal));

        await Should.ThrowAsync<ApprovalRequiredException>(() => Payments.VoidPaymentAsync(new VoidPaymentCommand(over.PaymentId, "Wrong amount")));
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.CustomersPaymentVoid, "mara", ManagerPin);
        var voidNumber = await Payments.VoidPaymentAsync(new VoidPaymentCommand(over.PaymentId, "Wrong amount", grant.Id));

        voidNumber.ShouldStartWith("PVD-");
        Store.CustomerPayments.Single(p => p.Id == over.PaymentId).Status.ShouldBe(CustomerPaymentStatus.Voided);
        Store.CustomerAccounts.Single().Balance.Amount.ShouldBe(2000m);
        Store.CustomerTransactions.Sum(t => t.Amount.Amount).ShouldBe(2000m);
    }

    [Fact]
    public async Task Payments_older_than_today_cannot_be_voided()
    {
        await SetUpAsync();
        var juan = await AddJuanAsync();
        var pay = await Payments.TakePaymentAsync(new TakePaymentCommand(juan, 100, "CASH"));
        _app.Clock.Advance(TimeSpan.FromDays(1));
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        await Should.ThrowAsync<ValidationException>(() => Payments.VoidPaymentAsync(new VoidPaymentCommand(pay.PaymentId, "late")));
    }

    [Fact]
    public async Task Statement_has_opening_balance_running_balance_and_filters()
    {
        await SetUpAsync();
        var juan = await AddJuanAsync();
        await Payments.AdjustAsync(new AdjustBalanceCommand(juan, 700, "Opening balance from the spreadsheet"));
        _app.Clock.Advance(TimeSpan.FromDays(2));
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        await Checkout.CompleteAsync(new CompleteSaleCommand(RiceCart(10, juan), [Charge(500)]));
        await Payments.TakePaymentAsync(new TakePaymentCommand(juan, 200, "CASH"));
        var today = DateOnly.FromDateTime(_app.Clock.UtcNow.ToLocalTime().Date);

        var all = await Customers.StatementAsync(new StatementQuery(juan, today.AddDays(-1), today.AddDays(1)));
        all.OpeningBalance.ShouldBe(700m);
        all.Lines.Count.ShouldBe(2);
        all.Lines[0].Balance.ShouldBe(1200m);
        all.TotalCharges.ShouldBe(500m);
        all.TotalPayments.ShouldBe(200m);
        all.ClosingBalance.ShouldBe(1000m);

        var paymentsOnly = await Customers.StatementAsync(new StatementQuery(juan, today.AddDays(-1), today.AddDays(1), StatementFilter.PaymentsOnly));
        paymentsOnly.Lines.Single().Payment.ShouldBe(200m);
        CustomerDocuments.StatementCsv(all).ShouldContain("Closing balance");
        ReceiptBuilder.ToText(CustomerDocuments.Statement(all, PaperWidth.Mm80)).ShouldContain(l => l.StartsWith("BALANCE DUE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Summary_lists_top_debtors_and_aging()
    {
        await SetUpAsync();
        var juan = await AddJuanAsync();
        var maria = await Customers.AddAsync(new AddCustomerCommand(null, "Maria", null, null, null, 9000));
        await Checkout.CompleteAsync(new CompleteSaleCommand(RiceCart(20, juan), [Charge(1000)]));
        _app.Clock.Advance(TimeSpan.FromDays(40));
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        await Checkout.CompleteAsync(new CompleteSaleCommand(RiceCart(80, maria), [Charge(4000)]));

        var summary = await Customers.SummaryAsync();

        summary.TotalOwed.ShouldBe(5000m);
        summary.CustomersOwing.ShouldBe(2);
        summary.TopDebtors[0].Name.ShouldBe("Maria");
        summary.Aging.Days31To60.ShouldBe(1000m);
        summary.Aging.Current.ShouldBe(4000m);
        (await Customers.ListAsync(null, owingOnly: true)).Select(r => r.Name).ShouldBe(["Maria", "Juan Dela Cruz"]);
    }

    [Fact]
    public async Task Past_due_customer_with_terms_needs_a_manager()
    {
        await SetUpAsync();
        var juan = await Customers.AddAsync(new AddCustomerCommand(null, "Juan", null, null, null, 10_000, TermsDays: 15));
        await Checkout.CompleteAsync(new CompleteSaleCommand(RiceCart(10, juan), [Charge(500)]));
        _app.Clock.Advance(TimeSpan.FromDays(20));
        await SignInAsCashier();

        (await Should.ThrowAsync<ApprovalRequiredException>(() =>
            Checkout.CompleteAsync(new CompleteSaleCommand(RiceCart(1, juan), [Charge(50)])))).Permission.ShouldBe(Permissions.CustomersCreditOverLimit);
        (await Customers.GetAsync(juan)).Aging.Days1To30.ShouldBe(500m);
    }

    [Fact]
    public async Task Csv_import_is_all_or_nothing_and_sets_opening_balances()
    {
        await SetUpAsync();
        var importer = _app.Get<CustomerCsvImporter>();
        const string Bad = "code,name,phone,credit_limit,opening_balance\nC0100,Ana,0917,5000,1200\nC0101,,0918,0,0\n";
        var bad = await importer.ImportAsync(Bad);
        bad.HasErrors.ShouldBeTrue();
        Store.Customers.ShouldBeEmpty();

        const string Good = "code,name,phone,credit_limit,terms_days,opening_balance\nC0100,Ana,0917,\"5,000\",30,1200\n,Ben,,0,,\n";
        var good = await importer.ImportAsync(Good);

        good.HasErrors.ShouldBeFalse();
        good.Added.ShouldBe(2);
        good.OpeningBalances.ShouldBe(1);
        Store.Customers.Single(c => c.Code == "C0100").TermsDays.ShouldBe(30);
        Store.Customers.Single(c => c.Name == "Ben").Code.ShouldBe("C0101");
        Store.CustomerTransactions.Single().Reason.ShouldBe(CustomerCsvImporter.OpeningBalanceReason);
        Store.CustomerAccounts.Single().Balance.Amount.ShouldBe(1200m);
    }

    [Fact]
    public async Task Cashiers_get_the_customer_rights_on_upgrade_and_see_balances_in_the_picker()
    {
        await SetUpAsync();
        var juan = await AddJuanAsync();
        await Checkout.CompleteAsync(new CompleteSaleCommand(RiceCart(10, juan), [Charge(500)]));
        await SignInAsCashier();

        var pick = (await Customers.SearchAsync("juan")).Single();

        pick.Balance.ShouldBe(500m);
        pick.Available.ShouldBe(4500m);
        await Should.ThrowAsync<ApprovalRequiredException>(() => Payments.AdjustAsync(new AdjustBalanceCommand(juan, -100, "Discount")));
    }
}
