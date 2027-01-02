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

/// <summary>Adds, edits and finds customers; balances, aging, top debtors and statements of account.</summary>
public sealed class CustomerHandler(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    ICustomerRepository customers,
    ICustomerLedgerRepository ledger,
    CustomerLedgerService ledgerService,
    IBranchRepository branches,
    IBusinessProfileRepository profiles,
    Compliance.ComplianceService compliance,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public const int PickerSize = 8;
    public const int MaxListRows = 2000;
    public const int RecentLines = 50;
    public const int TopDebtorCount = 10;

    /// <summary>Adds a customer. Cashiers (customers.add) may add cash-only customers; a limit or terms need customers.manage.</summary>
    public async Task<Guid> AddAsync(AddCustomerCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var needsManage = command.CreditLimit != 0 || command.TermsDays is not null;
        var actor = await authorization.EnsureAsync(needsManage ? Permissions.CustomersManage : Permissions.CustomersAdd, command.ApprovalId,
            cancellationToken);
        var now = clock.UtcNow;
        Customer? customer = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var code = string.IsNullOrWhiteSpace(command.Code) ? await customers.NextCodeAsync(actor.TenantId, ct) : command.Code.Trim().ToUpperInvariant();
            if (await customers.GetByCodeAsync(actor.TenantId, code, ct) is not null)
            {
                throw new ValidationException($"Customer code {code} is already used.");
            }

            await EnsureNameFreeAsync(actor, command.Name, command.Phone, null, ct);
            customer = Rule(() => new Customer(ids.NewId(), actor.TenantId, code, command.Name, command.Phone, command.Address, command.Notes,
                new Money(command.CreditLimit), command.TermsDays, now, actor.UserId));
            customers.Add(customer);
            await outbox.EnqueueAsync(CustomerEvents.CustomerSaved, "customer", customer.Id, CustomerLedgerService.CustomerPayload(customer), ct);
            await auditLog.AppendAsync(new AuditEntry("customer.created", "customer", customer.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { customer.Code, creditLimit = customer.CreditLimit.Amount, customer.TermsDays,
                    approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return customer!.Id;
    }

    public async Task UpdateAsync(UpdateCustomerCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CustomersManage, command.ApprovalId, cancellationToken);
        var now = clock.UtcNow;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var c = await ledgerService.LoadAsync(actor, command.CustomerId, ct);
            await EnsureNameFreeAsync(actor, command.Name, command.Phone, c.Id, ct);
            var before = new { c.Name, creditLimit = c.CreditLimit.Amount, c.TermsDays, status = c.Status.ToString() };
            Rule(() =>
            {
                c.SetDetails(command.Name, command.Phone, command.Address, command.Notes, now);
                c.SetCredit(new Money(command.CreditLimit), command.TermsDays, now);
                if (c.Status != command.Status)
                {
                    c.SetStatus(command.Status, now);
                }
            });
            await outbox.EnqueueAsync(CustomerEvents.CustomerSaved, "customer", c.Id, CustomerLedgerService.CustomerPayload(c), ct);
            await auditLog.AppendAsync(new AuditEntry("customer.updated", "customer", c.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, AuditJson.Of(before), AuditJson.Of(new { c.Name, creditLimit = c.CreditLimit.Amount, c.TermsDays,
                    status = c.Status.ToString(), approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    /// <summary>The till's customer picker: active and blocked customers matching the text, with balance and available credit.</summary>
    public async Task<IReadOnlyList<CustomerPick>> SearchAsync(string? text, int take = PickerSize, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.CustomersView, null, cancellationToken);
        var found = await customers.SearchAsync(actor.TenantId, text, Math.Clamp(take, 1, 50), includeInactive: false, cancellationToken);
        var balances = (await ledger.ListAccountsAsync(actor.BranchId, cancellationToken)).ToDictionary(a => a.CustomerId, a => a.Balance);
        return found.Select(c =>
        {
            var balance = balances.GetValueOrDefault(c.Id);
            return new CustomerPick(c.Id, c.Code, c.Name, c.Phone, balance.Amount, c.CreditLimit.Amount, CreditRules.Available(c, balance).Amount,
                c.Status);
        }).ToList();
    }

    /// <summary>Customers with their balance at this store. <paramref name="owingOnly"/> keeps those who owe.</summary>
    public async Task<IReadOnlyList<CustomerListRow>> ListAsync(string? text, bool owingOnly, bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.CustomersView, null, cancellationToken);
        var found = await customers.SearchAsync(actor.TenantId, text, MaxListRows, includeInactive, cancellationToken);
        var accounts = (await ledger.ListAccountsAsync(actor.BranchId, cancellationToken)).ToDictionary(a => a.CustomerId);
        return found.Select(c =>
            {
                var a = accounts.GetValueOrDefault(c.Id);
                var balance = a?.Balance ?? Money.Zero;
                return new CustomerListRow(c.Id, c.Code, c.Name, c.Phone, balance.Amount, c.CreditLimit.Amount, CreditRules.Available(c, balance).Amount,
                    a?.LastPaymentAt, c.Status);
            })
            .Where(r => !owingOnly || r.Balance > 0)
            .OrderByDescending(r => owingOnly ? r.Balance : 0)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<CustomerDetails> GetAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.CustomersView, null, cancellationToken);
        var c = await ledgerService.LoadAsync(actor, customerId, cancellationToken);
        var account = await ledger.GetAccountAsync(actor.BranchId, c.Id, cancellationToken);
        var zone = await ledgerService.ZoneAsync(actor.BranchId, cancellationToken);
        var lines = await ledger.ListTransactionsAsync(actor.BranchId, c.Id, null, null, cancellationToken);
        var aging = CustomerAging.Compute(lines.Select(l => CustomerLedgerService.ToAging(l, zone)), StoreTime.Day(clock.UtcNow, zone));
        var payments = (await ledger.ListPaymentsAsync(actor.BranchId, c.Id, 500, cancellationToken)).ToDictionary(p => p.Id);
        var today = StoreTime.Day(clock.UtcNow, zone);
        var balance = account?.Balance ?? Money.Zero;
        var recent = lines.AsEnumerable().Reverse().Take(RecentLines).Select(l =>
        {
            var payment = l.Type == CustomerTransactionType.Payment && l.ReferenceId is { } pid ? payments.GetValueOrDefault(pid) : null;
            var canVoid = payment is not null && payment.Status == CustomerPaymentStatus.Received && StoreTime.Day(payment.OccurredAt, zone) == today;
            return new LedgerRow(l.Id, StoreTime.ToLocal(l.OccurredAt, zone), l.Type, Describe(l, payment), l.ReferenceNumber, l.Amount.Amount,
                l.BalanceAfter.Amount, payment?.Id, canVoid);
        }).ToList();
        return new CustomerDetails(c.Id, c.Code, c.Name, c.Phone, c.Address, c.Notes, c.CreditLimit.Amount, c.TermsDays, c.Status, balance.Amount,
            account?.Owed.Amount ?? 0, account?.Advance.Amount ?? 0, CreditRules.Available(c, balance).Amount, account?.LastPaymentAt,
            AgingView.From(aging), recent, c.RowVersion);
    }

    /// <summary>Total utang of this store by age, and the top debtors.</summary>
    public async Task<ReceivablesSummary> SummaryAsync(int top = TopDebtorCount, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.CustomersView, null, cancellationToken);
        var accounts = await ledger.ListAccountsAsync(actor.BranchId, cancellationToken);
        var owing = accounts.Where(a => a.Balance > Money.Zero).ToList();
        var zone = await ledgerService.ZoneAsync(actor.BranchId, cancellationToken);
        var today = StoreTime.Day(clock.UtcNow, zone);
        var lines = owing.Count == 0
            ? []
            : await ledger.ListTransactionsForCustomersAsync(actor.BranchId, owing.Select(a => a.CustomerId).ToList(), cancellationToken);
        var agingByCustomer = lines.GroupBy(l => l.CustomerId)
            .ToDictionary(g => g.Key, g => CustomerAging.Compute(g.Select(l => CustomerLedgerService.ToAging(l, zone)), today));
        var people = (await customers.ListByIdsAsync(owing.Select(a => a.CustomerId).ToList(), cancellationToken)).ToDictionary(c => c.Id);
        decimal cur = 0, b30 = 0, b60 = 0, b90 = 0, over = 0;
        foreach (var r in agingByCustomer.Values)
        {
            cur += r.Current.Amount;
            b30 += r.Days1To30.Amount;
            b60 += r.Days31To60.Amount;
            b90 += r.Days61To90.Amount;
            over += r.Over90.Amount;
        }

        var topRows = owing.OrderByDescending(a => a.Balance.Amount)
            .Where(a => people.ContainsKey(a.CustomerId))
            .Take(Math.Clamp(top, 1, 100))
            .Select(a =>
            {
                var c = people[a.CustomerId];
                return new TopDebtor(c.Id, c.Code, c.Name, a.Balance.Amount, c.CreditLimit.Amount,
                    agingByCustomer.GetValueOrDefault(a.CustomerId)?.PastDue.Amount ?? 0);
            }).ToList();
        return new ReceivablesSummary(owing.Sum(a => a.Balance.Amount), accounts.Sum(a => a.Advance.Amount), owing.Count,
            new AgingView(cur, b30, b60, b90, over, 0), topRows);
    }

    /// <summary>Statement of account for one customer and a store-local date range (both days included).</summary>
    public async Task<CustomerStatement> StatementAsync(StatementQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var actor = await authorization.EnsureAsync(Permissions.CustomersView, null, cancellationToken);
        if (query.To < query.From)
        {
            throw new ValidationException("The end date is before the start date.");
        }

        var c = await ledgerService.LoadAsync(actor, query.CustomerId, cancellationToken);
        var branch = await branches.GetAsync(actor.BranchId, cancellationToken);
        var profile = await profiles.GetByTenantAsync(actor.TenantId, cancellationToken);
        var zone = StoreTime.Zone(branch?.TimeZone);
        var from = StoreTime.Bounds(query.From, zone).From;
        var to = StoreTime.Bounds(query.To, zone).To;
        var all = await ledger.ListTransactionsAsync(actor.BranchId, c.Id, null, to, cancellationToken);
        var opening = all.Where(l => l.OccurredAt < from).Sum(l => l.Amount.Amount);
        var inRange = all.Where(l => l.OccurredAt >= from).ToList();
        var shown = inRange.Where(l => query.Filter switch
        {
            StatementFilter.ChargesOnly => l.Amount > Money.Zero,
            StatementFilter.PaymentsOnly => l.Amount < Money.Zero,
            _ => true,
        }).Select(l => new StatementLine(StoreTime.ToLocal(l.OccurredAt, zone), Describe(l, null), l.ReferenceNumber,
            l.Amount > Money.Zero ? l.Amount.Amount : 0, l.Amount < Money.Zero ? -l.Amount.Amount : 0, l.BalanceAfter.Amount)).ToList();
        var closing = opening + inRange.Sum(l => l.Amount.Amount);
        return new CustomerStatement(profile?.DisplayName ?? "Store", branch?.Name ?? string.Empty, c.Code, c.Name, c.Phone, query.From, query.To,
            query.Filter, opening, shown, inRange.Where(l => l.Amount > Money.Zero).Sum(l => l.Amount.Amount),
            -inRange.Where(l => l.Amount < Money.Zero).Sum(l => l.Amount.Amount), closing, StoreTime.ToLocal(clock.UtcNow, zone),
            await compliance.RegistrationAsync(actor.DeviceId, clock.UtcNow, cancellationToken));
    }

    /// <summary>Whether the signed-in user may edit limits (the till shows "Add customer" with or without a limit).</summary>
    public async Task<bool> CanManageAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await permissionResolver.ResolveAsync(actor.UserId, actor.BranchId, cancellationToken)).Has(Permissions.CustomersManage);
    }

    internal static string Describe(CustomerTransaction l, CustomerPayment? payment) => l.Type switch
    {
        CustomerTransactionType.Charge => "Charge (utang)",
        CustomerTransactionType.Payment => payment is null ? "Payment" : $"Payment, {payment.MethodName}{(payment.Status == CustomerPaymentStatus.Voided ? " (voided)" : string.Empty)}",
        CustomerTransactionType.ChargeReversal => "Sale voided",
        CustomerTransactionType.PaymentReversal => "Payment voided",
        _ => $"Adjustment: {l.Reason}",
    };

    private async Task EnsureNameFreeAsync(Actor actor, string name, string? phone, Guid? self, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var same = (await customers.SearchAsync(actor.TenantId, name.Trim(), 20, includeInactive: true, ct))
            .Where(c => c.Id != self && string.Equals(c.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase)
                                     && string.Equals(c.Phone ?? string.Empty, phone?.Trim() ?? string.Empty, StringComparison.Ordinal))
            .ToList();
        if (same.Count > 0)
        {
            throw new ValidationException($"{same[0].Name} ({same[0].Code}) already exists with the same phone. Use that customer or add a phone number.");
        }
    }

    private static T Rule<T>(Func<T> change)
    {
        try
        {
            return change();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }

    private static void Rule(Action change) => Rule(() =>
    {
        change();
        return true;
    });
}
