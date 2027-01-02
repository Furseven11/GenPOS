using UniversalPOS.Domain.Customers;

namespace UniversalPOS.Application.Customers;

public static class CustomerEvents
{
    public const string CustomerSaved = "customers.customer.saved";
    public const string TransactionPosted = "customers.transaction.posted";
    public const string PaymentReceived = "customers.payment.received";
    public const string PaymentVoided = "customers.payment.voided";
}

/// <param name="Code">Empty = next free code (C0001, C0002, ...).</param>
/// <param name="CreditLimit">Above zero, or with terms, needs customers.manage (a cashier may add a cash-only customer).</param>
public sealed record AddCustomerCommand(string? Code, string Name, string? Phone, string? Address, string? Notes, decimal CreditLimit = 0,
    int? TermsDays = null, Guid? ApprovalId = null);

public sealed record UpdateCustomerCommand(Guid CustomerId, string Name, string? Phone, string? Address, string? Notes, decimal CreditLimit,
    int? TermsDays, CustomerStatus Status, Guid? ApprovalId = null);

/// <param name="Tendered">Cash handed over (0 = exactly the amount).</param>
public sealed record TakePaymentCommand(Guid CustomerId, decimal Amount, string MethodCode, decimal Tendered = 0, string? Reference = null,
    string? Remarks = null, Guid? ApprovalId = null);

public sealed record TakePaymentResult(Guid PaymentId, string Number, decimal Amount, decimal Change, decimal BalanceAfter, bool PaidWithCash);

public sealed record VoidPaymentCommand(Guid PaymentId, string Reason, Guid? ApprovalId = null);

/// <param name="Amount">Positive raises what the customer owes (e.g. an opening balance), negative lowers it.</param>
public sealed record AdjustBalanceCommand(Guid CustomerId, decimal Amount, string Reason, Guid? ApprovalId = null);

/// <summary>A customer as the till's picker shows it.</summary>
public sealed record CustomerPick(Guid Id, string Code, string Name, string? Phone, decimal Balance, decimal CreditLimit, decimal Available,
    CustomerStatus Status);

public sealed record CustomerListRow(Guid Id, string Code, string Name, string? Phone, decimal Balance, decimal CreditLimit, decimal Available,
    DateTimeOffset? LastPaymentAt, CustomerStatus Status);

public sealed record AgingView(decimal Current, decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90, decimal Advance)
{
    public decimal Owed => Current + Days1To30 + Days31To60 + Days61To90 + Over90;

    public static AgingView From(AgingResult r) => new(r.Current.Amount, r.Days1To30.Amount, r.Days31To60.Amount, r.Days61To90.Amount,
        r.Over90.Amount, r.Advance.Amount);
}

public sealed record LedgerRow(Guid Id, DateTimeOffset OccurredAt, CustomerTransactionType Type, string Description, string? Reference,
    decimal Amount, decimal BalanceAfter, Guid? PaymentId, bool CanVoid);

public sealed record CustomerDetails(
    Guid Id,
    string Code,
    string Name,
    string? Phone,
    string? Address,
    string? Notes,
    decimal CreditLimit,
    int? TermsDays,
    CustomerStatus Status,
    decimal Balance,
    decimal Owed,
    decimal Advance,
    decimal Available,
    DateTimeOffset? LastPaymentAt,
    AgingView Aging,
    IReadOnlyList<LedgerRow> RecentLines,
    long RowVersion);

public sealed record TopDebtor(Guid Id, string Code, string Name, decimal Balance, decimal CreditLimit, decimal PastDue);

/// <summary>Utang of the store: totals by age and the biggest balances.</summary>
public sealed record ReceivablesSummary(decimal TotalOwed, decimal TotalAdvance, int CustomersOwing, AgingView Aging, IReadOnlyList<TopDebtor> TopDebtors);

public enum StatementFilter
{
    All = 0,
    ChargesOnly = 1,
    PaymentsOnly = 2,
}

public sealed record StatementQuery(Guid CustomerId, DateOnly From, DateOnly To, StatementFilter Filter = StatementFilter.All);

public sealed record StatementLine(DateTimeOffset OccurredAt, string Description, string? Reference, decimal Charge, decimal Payment, decimal Balance);

public sealed record CustomerStatement(
    string BusinessName,
    string StoreName,
    string CustomerCode,
    string CustomerName,
    string? Phone,
    DateOnly From,
    DateOnly To,
    StatementFilter Filter,
    decimal OpeningBalance,
    IReadOnlyList<StatementLine> Lines,
    decimal TotalCharges,
    decimal TotalPayments,
    decimal ClosingBalance,
    DateTimeOffset PrintedAtLocal,
    Domain.Compliance.TerminalRegistration? Registration = null);

public sealed record CustomerImportIssue(int Line, string? Code, string Message);

public sealed record CustomerImportSummary(int Rows, int Added, int Updated, int OpeningBalances, IReadOnlyList<CustomerImportIssue> Errors)
{
    public bool HasErrors => Errors.Count > 0;
}
