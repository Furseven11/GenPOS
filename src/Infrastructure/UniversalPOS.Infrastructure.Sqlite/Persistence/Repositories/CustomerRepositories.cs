using System.Globalization;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Customers;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class CustomerRepository(LocalDbContext db) : ICustomerRepository
{
    public async Task<Customer?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Customers.Local.FirstOrDefault(c => c.Id == id) ?? await db.Customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

    public async Task<Customer?> GetByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        var upper = code.Trim().ToUpperInvariant();
        return db.Customers.Local.FirstOrDefault(c => c.TenantId == tenantId && c.Code == upper)
               ?? await db.Customers.FirstOrDefaultAsync(c => c.TenantId == tenantId && c.Code == upper, cancellationToken);
    }

    public async Task<IReadOnlyList<Customer>> SearchAsync(Guid tenantId, string? text, int take, bool includeInactive,
        CancellationToken cancellationToken = default)
    {
        var q = db.Customers.AsNoTracking().Where(c => c.TenantId == tenantId);
        if (!includeInactive)
        {
            q = q.Where(c => c.Status != CustomerStatus.Inactive);
        }

        // Every word must appear in the name, code or phone (LIKE is case-insensitive for ASCII in SQLite).
        foreach (var word in (text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pattern = "%" + word.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal) + "%";
            q = q.Where(c => EF.Functions.Like(c.Name, pattern, "\\") || EF.Functions.Like(c.Code, pattern, "\\")
                             || (c.Phone != null && EF.Functions.Like(c.Phone, pattern, "\\")));
        }

        return await q.OrderBy(c => c.Name).Take(take).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Customer>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new List<Customer>();
        foreach (var chunk in ids.Distinct().Chunk(500))
        {
            result.AddRange(await db.Customers.AsNoTracking().Where(c => chunk.Contains(c.Id)).ToListAsync(cancellationToken));
        }

        return result;
    }

    public async Task<string> NextCodeAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var codes = await db.Customers.AsNoTracking().Where(c => c.TenantId == tenantId && c.Code.StartsWith("C")).Select(c => c.Code)
            .ToListAsync(cancellationToken);
        codes.AddRange(db.Customers.Local.Where(c => c.TenantId == tenantId).Select(c => c.Code));
        var max = codes.Where(c => c.Length > 1 && c[0] == 'C')
            .Select(c => int.TryParse(c.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max();
        return string.Create(CultureInfo.InvariantCulture, $"C{max + 1:0000}");
    }

    public void Add(Customer customer) => db.Customers.Add(customer);
}

internal sealed class CustomerLedgerRepository(LocalDbContext db) : ICustomerLedgerRepository
{
    public async Task<CustomerAccount?> GetAccountAsync(Guid branchId, Guid customerId, CancellationToken cancellationToken = default) =>
        db.CustomerAccounts.Local.FirstOrDefault(a => a.BranchId == branchId && a.CustomerId == customerId)
        ?? await db.CustomerAccounts.FirstOrDefaultAsync(a => a.BranchId == branchId && a.CustomerId == customerId, cancellationToken);

    public async Task<IReadOnlyList<CustomerAccount>> ListAccountsAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        await db.CustomerAccounts.AsNoTracking().Where(a => a.BranchId == branchId).ToListAsync(cancellationToken);

    public void Add(CustomerAccount account) => db.CustomerAccounts.Add(account);

    public void Add(CustomerTransaction transaction) => db.CustomerTransactions.Add(transaction);

    public async Task<IReadOnlyList<CustomerTransaction>> ListTransactionsAsync(Guid branchId, Guid customerId, DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc, CancellationToken cancellationToken = default)
    {
        var q = db.CustomerTransactions.AsNoTracking().Where(t => t.BranchId == branchId && t.CustomerId == customerId);
        if (fromUtc is { } from)
        {
            q = q.Where(t => t.OccurredAt >= from);
        }

        if (toUtc is { } to)
        {
            q = q.Where(t => t.OccurredAt < to);
        }

        return await q.OrderBy(t => t.OccurredAt).ThenBy(t => t.Id).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CustomerTransaction>> ListTransactionsForCustomersAsync(Guid branchId, IReadOnlyCollection<Guid> customerIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(customerIds);
        var result = new List<CustomerTransaction>();
        foreach (var chunk in customerIds.Distinct().Chunk(500))
        {
            result.AddRange(await db.CustomerTransactions.AsNoTracking().Where(t => t.BranchId == branchId && chunk.Contains(t.CustomerId))
                .ToListAsync(cancellationToken));
        }

        return result.OrderBy(t => t.OccurredAt).ThenBy(t => t.Id).ToList();
    }

    public async Task<CustomerTransaction?> GetByReferenceAsync(string referenceType, Guid referenceId, CancellationToken cancellationToken = default) =>
        db.CustomerTransactions.Local.FirstOrDefault(t => t.ReferenceType == referenceType && t.ReferenceId == referenceId)
        ?? await db.CustomerTransactions.AsNoTracking().Where(t => t.ReferenceType == referenceType && t.ReferenceId == referenceId)
            .OrderBy(t => t.OccurredAt).FirstOrDefaultAsync(cancellationToken);

    public void Add(CustomerPayment payment) => db.CustomerPayments.Add(payment);

    public void Add(CustomerPaymentVoid paymentVoid) => db.CustomerPaymentVoids.Add(paymentVoid);

    public async Task<CustomerPayment?> GetPaymentAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.CustomerPayments.Local.FirstOrDefault(p => p.Id == id) ?? await db.CustomerPayments.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

    public Task<CustomerPaymentVoid?> GetPaymentVoidAsync(Guid paymentId, CancellationToken cancellationToken = default) =>
        db.CustomerPaymentVoids.AsNoTracking().FirstOrDefaultAsync(v => v.PaymentId == paymentId, cancellationToken);

    public async Task<IReadOnlyList<CustomerPayment>> ListPaymentsAsync(Guid branchId, Guid customerId, int take,
        CancellationToken cancellationToken = default) =>
        await db.CustomerPayments.AsNoTracking().Where(p => p.BranchId == branchId && p.CustomerId == customerId)
            .OrderByDescending(p => p.OccurredAt).Take(take).ToListAsync(cancellationToken);
}
