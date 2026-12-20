using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Expenses;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.Domain.Tests;

public sealed class PurchasingDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 2, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Branch = Guid.CreateVersion7();
    private static readonly Guid Device = Guid.CreateVersion7();
    private static readonly Guid User = Guid.CreateVersion7();

    private static Money M(decimal v) => new(v);

    private static Quantity Q(decimal v) => new(v);

    [Fact]
    public void A_supplier_needs_a_name_and_sensible_terms()
    {
        var s = new Supplier(Guid.CreateVersion7(), Tenant, "S0001", "Rice Mill Inc.", "Mang Jose", "0917", null, null, 30, null, Now, User);
        s.TermsDays.ShouldBe(30);
        s.IsActive.ShouldBeTrue();
        Should.Throw<DomainException>(() => new Supplier(Guid.CreateVersion7(), Tenant, "S0002", " ", null, null, null, null, null, null, Now, User));
        Should.Throw<DomainException>(() => s.SetDetails("X", null, null, null, null, 0, null, Now));
        s.SetStatus(SupplierStatus.Inactive, Now);
        s.IsActive.ShouldBeFalse();
    }

    [Fact]
    public void The_supplier_balance_follows_the_ledger_and_signs_are_checked()
    {
        var account = new SupplierAccount(Guid.CreateVersion7(), Tenant, Branch, Guid.CreateVersion7(), Now);
        var delivery = account.Post(Guid.CreateVersion7(), Device, User, SupplierTransactionType.Delivery, M(25000), new SupplierReference("delivery", null, "DLV-1"),
            null, null, null, null, new DateOnly(2027, 1, 12), null, Now, null);
        account.Post(Guid.CreateVersion7(), Device, User, SupplierTransactionType.Payment, M(-10000), new SupplierReference("supplier_payment", null, "SPY-1"),
            "CASH", "Cash", null, null, null, Guid.CreateVersion7(), Now, User);
        account.Balance.ShouldBe(M(15000));
        account.TransactionCount.ShouldBe(2);
        delivery.BalanceAfter.ShouldBe(M(25000));

        Should.Throw<DomainException>(() => account.Post(Guid.CreateVersion7(), Device, User, SupplierTransactionType.Payment, M(100),
            new SupplierReference("x", null, null), "CASH", "Cash", null, null, null, null, Now, null));
        Should.Throw<DomainException>(() => account.Post(Guid.CreateVersion7(), Device, User, SupplierTransactionType.Payment, M(-100),
            new SupplierReference("x", null, null), null, null, null, null, null, null, Now, null));
        Should.Throw<DomainException>(() => account.Post(Guid.CreateVersion7(), Device, User, SupplierTransactionType.Adjustment, M(-100),
            new SupplierReference("x", null, null), null, null, null, null, null, null, Now, null));
        Should.Throw<DomainException>(() => account.Post(Guid.CreateVersion7(), Device, User, SupplierTransactionType.DeliveryReversal, M(-100),
            new SupplierReference("x", null, null), null, null, null, null, null, null, Now, null));
        account.Balance.ShouldBe(M(15000));
    }

    [Fact]
    public void A_purchase_order_is_received_in_parts_and_cancelled_orders_stay_closed()
    {
        var rice = Guid.CreateVersion7();
        var feed = Guid.CreateVersion7();
        var sack = Guid.CreateVersion7();
        var po = new PurchaseOrder(Guid.CreateVersion7(), Tenant, Branch, Device, "PO-1", Guid.CreateVersion7(), null, null, Now, User);
        Should.Throw<DomainException>(() => po.MarkOrdered(Now));
        po.Edit(po.SupplierId, null, null, [new PurchaseOrderLine(rice, sack, Q(20), M(1000)), new PurchaseOrderLine(feed, sack, Q(10), M(1500))], Now);
        po.ExpectedTotal.ShouldBe(M(35000));
        Should.Throw<DomainException>(() => po.Receive(new Dictionary<int, Quantity> { [1] = Q(5) }, Now));
        po.MarkOrdered(Now);
        Should.Throw<DomainException>(() => po.Edit(po.SupplierId, null, null, [], Now));

        po.Receive(new Dictionary<int, Quantity> { [1] = Q(12) }, Now);
        po.Status.ShouldBe(PurchaseOrderStatus.PartlyReceived);
        po.Lines[0].Open.ShouldBe(Q(8));
        po.Receive(new Dictionary<int, Quantity> { [1] = Q(8), [2] = Q(10) }, Now);
        po.Status.ShouldBe(PurchaseOrderStatus.Received);
        po.Unreceive(new Dictionary<int, Quantity> { [2] = Q(10) }, Now);
        po.Status.ShouldBe(PurchaseOrderStatus.PartlyReceived);
        po.Cancel(Now);
        Should.Throw<DomainException>(() => po.Receive(new Dictionary<int, Quantity> { [2] = Q(1) }, Now));
        Should.Throw<DomainException>(() => new PurchaseOrderLine(rice, sack, Q(0), M(1)));
    }

    [Fact]
    public void Only_deliveries_have_a_supplier_link()
    {
        var delivery = new StockDocument(Guid.CreateVersion7(), Tenant, Branch, Device, StockDocumentType.Delivery, Now, User);
        var supplier = Guid.CreateVersion7();
        delivery.SetSupplier(supplier, Guid.CreateVersion7(), Now);
        delivery.SupplierId.ShouldBe(supplier);
        Should.Throw<DomainException>(() => delivery.SetSupplier(null, Guid.CreateVersion7(), Now));
        var adjustment = new StockDocument(Guid.CreateVersion7(), Tenant, Branch, Device, StockDocumentType.Adjustment, Now, User);
        Should.Throw<DomainException>(() => adjustment.SetSupplier(supplier, null, Now));
    }

    [Fact]
    public void Expenses_need_an_amount_and_a_drawer_expense_needs_its_cash_out()
    {
        var category = ExpenseSettings.Default.Categories[3];
        var e = new Expense(Guid.CreateVersion7(), Tenant, Branch, Device, User, "EXP-1", new DateOnly(2026, 12, 13), category, "Tricycle fare", M(350),
            ExpensePaidFrom.Drawer, null, null, null, Guid.CreateVersion7(), Now, User);
        e.CategoryName.ShouldBe("Transportation");
        Should.Throw<DomainException>(() => new Expense(Guid.CreateVersion7(), Tenant, Branch, Device, User, "EXP-2", new DateOnly(2026, 12, 13),
            category, "Fare", M(350), ExpensePaidFrom.Drawer, null, null, null, null, Now, null));
        Should.Throw<DomainException>(() => new Expense(Guid.CreateVersion7(), Tenant, Branch, Device, User, "EXP-3", new DateOnly(2026, 12, 13),
            category, "Fare", M(0), ExpensePaidFrom.Outside, "GCash", null, null, null, Now, null));
        e.Void("Wrong amount", User, Now);
        e.Status.ShouldBe(ExpenseStatus.Voided);
        Should.Throw<DomainException>(() => e.Void("Again", User, Now));
    }

    [Fact]
    public void Expense_settings_and_version_8_permissions()
    {
        ExpenseSettings.Default.Validate();
        Should.Throw<DomainException>(() => new ExpenseSettings([new("RENT", "Rent"), new("rent", "Rent 2")]).Validate());
        Should.Throw<DomainException>(() => new ExpenseSettings([new(ExpenseSettings.Uncategorised, "X")]).Validate());
        Permissions.CatalogVersion.ShouldBeGreaterThanOrEqualTo(8);
        var v8 = Permissions.All.Where(p => p.Since == 8).Select(p => p.Key).ToList();
        v8.ShouldContain(Permissions.ReportsProfit);
        v8.Count.ShouldBe(10);
        SystemRoles.Defaults.Single(r => r.Code == SystemRoles.Manager).Permissions.ShouldNotContain(Permissions.ReportsProfit);
        SystemRoles.Defaults.Single(r => r.Code == SystemRoles.Admin).Permissions.ShouldContain(Permissions.ReportsProfit);
        SystemRoles.Defaults.Single(r => r.Code == SystemRoles.Cashier).Permissions.ShouldNotContain(Permissions.ExpensesRecord);
    }
}
