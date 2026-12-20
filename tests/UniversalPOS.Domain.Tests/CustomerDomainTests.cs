using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Domain.Tests;

public sealed class CustomerDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 1, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Branch = Guid.CreateVersion7();
    private static readonly Guid Device = Guid.CreateVersion7();
    private static readonly Guid User = Guid.CreateVersion7();
    private static readonly DateOnly Today = new(2026, 12, 12);

    private static Money M(decimal v) => new(v);

    private static Customer NewCustomer(decimal limit = 5000, int? terms = null) =>
        new(Guid.CreateVersion7(), Tenant, "C0001", "Juan Dela Cruz", "0917 000 0000", null, null, M(limit), terms, Now, User);

    private static CustomerReference Ref(string type = "sale") => new(type, Guid.CreateVersion7(), "SAL-1-000001");

    private static CustomerTransaction Post(CustomerAccount a, CustomerTransactionType type, decimal amount, Guid? reversalOf = null,
        string? reason = null) =>
        a.Post(Guid.CreateVersion7(), Device, User, type, M(amount), Ref(), reason, reversalOf, null, Now, null);

    [Fact]
    public void Customer_requires_a_name_and_a_sane_limit_and_terms()
    {
        Assert.Throws<DomainException>(() => new Customer(Guid.CreateVersion7(), Tenant, "C1", " ", null, null, null, M(0), null, Now, null));
        Assert.Throws<DomainException>(() => new Customer(Guid.CreateVersion7(), Tenant, "C1", "A", null, null, null, M(-1), null, Now, null));
        Assert.Throws<DomainException>(() => new Customer(Guid.CreateVersion7(), Tenant, "C1", "A", null, null, null, M(0), 0, Now, null));
        var c = NewCustomer();
        c.SetCredit(M(10_000), 30, Now.AddHours(1));
        Assert.Equal(10_000m, c.CreditLimit.Amount);
        Assert.Equal(30, c.TermsDays);
        Assert.Equal(2, c.RowVersion);
    }

    [Fact]
    public void Ledger_lines_check_their_sign_and_move_the_balance_with_balance_after()
    {
        var a = new CustomerAccount(Guid.CreateVersion7(), Tenant, Branch, Guid.CreateVersion7(), Now);
        var charge = Post(a, CustomerTransactionType.Charge, 3000);
        Assert.Equal(3000m, charge.BalanceAfter.Amount);
        var pay = Post(a, CustomerTransactionType.Payment, -1000);
        Assert.Equal(2000m, pay.BalanceAfter.Amount);
        Assert.Equal(Now, a.LastPaymentAt);
        Assert.Throws<DomainException>(() => Post(a, CustomerTransactionType.Charge, -5));
        Assert.Throws<DomainException>(() => Post(a, CustomerTransactionType.Payment, 5));
        Assert.Throws<DomainException>(() => Post(a, CustomerTransactionType.ChargeReversal, -5));
        Assert.Throws<DomainException>(() => Post(a, CustomerTransactionType.Adjustment, 100));
        Assert.Equal(2000m, a.Balance.Amount);
        Assert.Equal(2, a.TransactionCount);
    }

    [Fact]
    public void Overpayment_becomes_an_advance_not_negative_utang()
    {
        var a = new CustomerAccount(Guid.CreateVersion7(), Tenant, Branch, Guid.CreateVersion7(), Now);
        Post(a, CustomerTransactionType.Charge, 500);
        Post(a, CustomerTransactionType.Payment, -800);
        Assert.Equal(-300m, a.Balance.Amount);
        Assert.Equal(0m, a.Owed.Amount);
        Assert.Equal(300m, a.Advance.Amount);
    }

    [Fact]
    public void Aging_pays_oldest_first_and_reversals_cancel_their_own_charge()
    {
        var old = Guid.CreateVersion7();
        var mid = Guid.CreateVersion7();
        var recent = Guid.CreateVersion7();
        var lines = new List<AgingLine>
        {
            new(old, CustomerTransactionType.Charge, M(1000), Today.AddDays(-95), null, null),
            new(mid, CustomerTransactionType.Charge, M(2000), Today.AddDays(-40), null, null),
            new(recent, CustomerTransactionType.Charge, M(500), Today, null, null),
            new(Guid.CreateVersion7(), CustomerTransactionType.ChargeReversal, M(-500), Today, null, recent),
            new(Guid.CreateVersion7(), CustomerTransactionType.Payment, M(-1200), Today.AddDays(-1), null, null),
        };
        var r = CustomerAging.Compute(lines, Today);
        Assert.Equal(0m, r.Over90.Amount);
        Assert.Equal(1800m, r.Days31To60.Amount);
        Assert.Equal(0m, r.Current.Amount);
        Assert.Equal(1800m, r.Owed.Amount);
        Assert.Equal(Today.AddDays(-40), r.OldestUnpaidDue);
    }

    [Fact]
    public void Aging_counts_from_the_due_date_when_there_are_terms_and_keeps_leftover_credit_as_advance()
    {
        var lines = new List<AgingLine>
        {
            new(Guid.CreateVersion7(), CustomerTransactionType.Charge, M(1000), Today.AddDays(-20), Today.AddDays(10), null),
            new(Guid.CreateVersion7(), CustomerTransactionType.Charge, M(400), Today.AddDays(-45), Today.AddDays(-15), null),
        };
        var r = CustomerAging.Compute(lines, Today);
        Assert.Equal(1000m, r.Current.Amount);
        Assert.Equal(400m, r.Days1To30.Amount);
        Assert.Equal(400m, r.PastDue.Amount);

        lines.Add(new(Guid.CreateVersion7(), CustomerTransactionType.Payment, M(-1500), Today, null, null));
        var paid = CustomerAging.Compute(lines, Today);
        Assert.Equal(0m, paid.Owed.Amount);
        Assert.Equal(100m, paid.Advance.Amount);
        Assert.Null(paid.OldestUnpaidDue);
    }

    [Fact]
    public void Credit_check_flags_over_limit_blocked_and_past_due()
    {
        var c = NewCustomer(limit: 5000);
        Assert.Empty(CreditRules.Check(c, M(2000), M(3000), false));
        Assert.Equal([CreditIssue.OverLimit], CreditRules.Check(c, M(2000), M(3000.01m), false));
        Assert.Empty(CreditRules.Check(c, M(-500), M(5500), false));
        c.SetStatus(CustomerStatus.Blocked, Now);
        Assert.Equal([CreditIssue.Blocked, CreditIssue.PastDue], CreditRules.Check(c, M(0), M(10), true));
        c.SetStatus(CustomerStatus.Inactive, Now);
        Assert.Throws<DomainException>(() => CreditRules.Check(c, M(0), M(10), false));
        Assert.Equal(0m, CreditRules.Available(NewCustomer(limit: 0), M(0)).Amount);
        Assert.Equal(5500m, CreditRules.Available(NewCustomer(limit: 5000), M(-500)).Amount);
    }

    [Fact]
    public void Customer_payment_handles_cash_change_and_exact_non_cash()
    {
        var p = new CustomerPayment(Guid.CreateVersion7(), Tenant, Branch, Device, User, Guid.CreateVersion7(), "PAY-1-000001", "CASH", "Cash",
            true, M(750), M(1000), null, "partial", Now);
        Assert.Equal(250m, p.Change.Amount);
        Assert.Throws<DomainException>(() => new CustomerPayment(Guid.CreateVersion7(), Tenant, Branch, Device, User, Guid.CreateVersion7(),
            "PAY-1-000002", "GCASH", "GCash", false, M(750), M(1000), "R1", null, Now));
        Assert.Throws<DomainException>(() => new CustomerPayment(Guid.CreateVersion7(), Tenant, Branch, Device, User, Guid.CreateVersion7(),
            "PAY-1-000003", "CASH", "Cash", true, M(0), M(0), null, null, Now));
        p.MarkVoided(Guid.CreateVersion7());
        Assert.Throws<DomainException>(() => p.MarkVoided(Guid.CreateVersion7()));
    }

    [Fact]
    public void A_charged_sale_needs_a_customer_and_reports_the_charged_part()
    {
        var line = new SaleLineDraft(Guid.CreateVersion7(), "SKU", "Rice", Guid.CreateVersion7(), "KG", new Quantity(10), new Quantity(10),
            M(50), M(50), LinePriceSource.Retail, Money.Zero, Guid.CreateVersion7(), TaxKind.Vat, 0.12m, true, M(40));
        var tenders = new List<TenderDraft>
        {
            new("CASH", "Cash", true, M(100), null),
            new(PaymentMethodSetting.AccountCode, "Charge to account", false, M(400), null),
        };
        Assert.Throws<DomainException>(() => new Sale(Guid.CreateVersion7(), Tenant, Branch, Device, User, "SAL-1", PriceMode.Auto, null,
            [line], Money.Zero, tenders, Now, null));
        var sale = new Sale(Guid.CreateVersion7(), Tenant, Branch, Device, User, "SAL-1", PriceMode.Auto, "Juan", [line], Money.Zero, tenders,
            Now, null, Guid.CreateVersion7());
        Assert.Equal(400m, sale.ChargedAmount.Amount);
        Assert.Equal(0m, sale.Change.Amount);
        Assert.True(SalesSettings.Default.Method("account")!.IsAccount);
    }
}
