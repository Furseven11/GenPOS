using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Customers;

/// <summary>The outcome of the credit check for a charge.</summary>
public sealed record CreditCheck(Customer Customer, Money Balance, IReadOnlyList<CreditIssue> Issues);

/// <summary>
/// Posts customer ledger lines (balance projection + line + outbox event in the caller's unit of work) and makes the credit
/// check used at checkout. Shared by the till, payments and adjustments.
/// </summary>
public sealed class CustomerLedgerService(
    ICustomerRepository customers,
    ICustomerLedgerRepository ledger,
    IBranchRepository branches,
    IOutboxWriter outbox,
    IIdGenerator ids,
    IClock clock)
{
    public async Task<Customer> LoadAsync(Actor actor, Guid customerId, CancellationToken ct)
    {
        var customer = await customers.GetAsync(customerId, ct);
        if (customer is null || customer.TenantId != actor.TenantId)
        {
            throw new ValidationException("Customer not found.");
        }

        return customer;
    }

    public async Task<Money> BalanceAsync(Guid branchId, Guid customerId, CancellationToken ct) =>
        (await ledger.GetAccountAsync(branchId, customerId, ct))?.Balance ?? Money.Zero;

    public async Task<AgingResult> AgingAsync(Guid branchId, Guid customerId, CancellationToken ct)
    {
        var zone = await ZoneAsync(branchId, ct);
        var lines = await ledger.ListTransactionsAsync(branchId, customerId, null, null, ct);
        return CustomerAging.Compute(lines.Select(l => ToAging(l, zone)), StoreTime.Day(clock.UtcNow, zone));
    }

    /// <summary>Checks a charge against the limit, status and due dates (nothing is written).</summary>
    public async Task<CreditCheck> CheckAsync(Actor actor, Guid customerId, Money charge, CancellationToken ct)
    {
        var customer = await LoadAsync(actor, customerId, ct);
        var balance = await BalanceAsync(actor.BranchId, customerId, ct);
        var pastDue = customer.TermsDays is not null && (await AgingAsync(actor.BranchId, customerId, ct)).PastDue > Money.Zero;
        try
        {
            return new CreditCheck(customer, balance, CreditRules.Check(customer, balance, charge, pastDue));
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }

    /// <summary>The permission a charge needs: the over-limit right when the check found an issue, else the charge right.</summary>
    public static string PermissionFor(CreditCheck check) =>
        check.Issues.Count > 0 ? Permissions.CustomersCreditOverLimit : Permissions.CustomersCharge;

    public static string Describe(IReadOnlyList<CreditIssue> issues) => string.Join(", ", issues.Select(i => i switch
    {
        CreditIssue.OverLimit => "over the credit limit",
        CreditIssue.Blocked => "customer is blocked",
        _ => "has utang past due",
    }));

    /// <summary>Adds a ledger line, moves the balance and queues the sync event. Call inside the unit of work.</summary>
    public async Task<CustomerTransaction> PostAsync(Actor actor, Customer customer, CustomerTransactionType type, Money amount,
        CustomerReference reference, string? reason, Guid? reversalOfId, Guid? approvedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(customer);
        var now = clock.UtcNow;
        var account = await ledger.GetAccountAsync(actor.BranchId, customer.Id, ct);
        if (account is null)
        {
            account = new CustomerAccount(ids.NewId(), actor.TenantId, actor.BranchId, customer.Id, now);
            ledger.Add(account);
        }

        DateOnly? due = null;
        if (type == CustomerTransactionType.Charge && customer.TermsDays is { } terms)
        {
            due = StoreTime.Day(now, await ZoneAsync(actor.BranchId, ct)).AddDays(terms);
        }

        CustomerTransaction line;
        try
        {
            line = account.Post(ids.NewId(), actor.DeviceId, actor.UserId, type, amount, reference, reason, reversalOfId, due, now, approvedBy);
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        ledger.Add(line);
        await outbox.EnqueueAsync(CustomerEvents.TransactionPosted, "customer_transaction", line.Id, new
        {
            line.Id,
            line.TenantId,
            line.BranchId,
            line.CustomerId,
            line.DeviceId,
            line.UserId,
            Type = line.Type.ToString(),
            Amount = line.Amount.Amount,
            BalanceAfter = line.BalanceAfter.Amount,
            line.ReferenceType,
            line.ReferenceId,
            line.ReferenceNumber,
            line.Reason,
            line.ReversalOfId,
            line.DueDate,
            line.OccurredAt,
            line.ApprovedBy,
        }, ct);
        return line;
    }

    internal async Task<TimeZoneInfo> ZoneAsync(Guid branchId, CancellationToken ct) =>
        StoreTime.Zone((await branches.GetAsync(branchId, ct))?.TimeZone);

    internal static AgingLine ToAging(CustomerTransaction l, TimeZoneInfo zone) =>
        new(l.Id, l.Type, l.Amount, StoreTime.Day(l.OccurredAt, zone), l.DueDate, l.ReversalOfId);

    internal static object CustomerPayload(Customer c) => new
    {
        c.Id,
        c.TenantId,
        c.Code,
        c.Name,
        c.Phone,
        c.Address,
        c.Notes,
        CreditLimit = c.CreditLimit.Amount,
        c.TermsDays,
        Status = c.Status.ToString(),
        c.RowVersion,
        c.UpdatedAt,
    };
}
