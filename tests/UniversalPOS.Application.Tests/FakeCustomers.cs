using System.Globalization;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Customers;

namespace UniversalPOS.Application.Tests;

/// <summary>Customer repositories of the fake store. Objects added in a unit of work are visible to reads in the same unit of work.</summary>
internal sealed partial class FakeStore : ICustomerRepository, ICustomerLedgerRepository
{
    private readonly List<Customer> _pendingCustomers = [];
    private readonly List<CustomerAccount> _pendingAccounts = [];

    public List<Customer> Customers { get; } = [];
    public List<CustomerAccount> CustomerAccounts { get; } = [];
    public List<CustomerTransaction> CustomerTransactions { get; } = [];
    public List<CustomerPayment> CustomerPayments { get; } = [];
    public List<CustomerPaymentVoid> CustomerPaymentVoids { get; } = [];

    partial void ClearPending()
    {
        _pendingCustomers.Clear();
        _pendingAccounts.Clear();
    }

    private IEnumerable<Customer> AllCustomers => Customers.Concat(_pendingCustomers);

    Task<Customer?> ICustomerRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(AllCustomers.FirstOrDefault(c => c.Id == id));

    public Task<Customer?> GetByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken = default) =>
        Task.FromResult(AllCustomers.FirstOrDefault(c => c.TenantId == tenantId && string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase)));

    public Task<IReadOnlyList<Customer>> SearchAsync(Guid tenantId, string? text, int take, bool includeInactive,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Customer>>(AllCustomers
            .Where(c => c.TenantId == tenantId && (includeInactive || c.IsActive))
            .Where(c => string.IsNullOrWhiteSpace(text) || c.Name.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase)
                        || c.Code.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase) || (c.Phone ?? "").Contains(text.Trim(), StringComparison.Ordinal))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Take(take).ToList());

    Task<IReadOnlyList<Customer>> ICustomerRepository.ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Customer>>(AllCustomers.Where(c => ids.Contains(c.Id)).ToList());

    public Task<string> NextCodeAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var max = AllCustomers.Where(c => c.TenantId == tenantId && c.Code.Length > 1 && c.Code[0] == 'C')
            .Select(c => int.TryParse(c.Code[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        return Task.FromResult($"C{max + 1:0000}");
    }

    public void Add(Customer customer)
    {
        _pendingCustomers.Add(customer);
        Stage(() => Customers.Add(customer));
    }

    public Task<CustomerAccount?> GetAccountAsync(Guid branchId, Guid customerId, CancellationToken cancellationToken = default) =>
        Task.FromResult(CustomerAccounts.Concat(_pendingAccounts).FirstOrDefault(a => a.BranchId == branchId && a.CustomerId == customerId));

    public Task<IReadOnlyList<CustomerAccount>> ListAccountsAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CustomerAccount>>(CustomerAccounts.Where(a => a.BranchId == branchId).ToList());

    public void Add(CustomerAccount account)
    {
        _pendingAccounts.Add(account);
        Stage(() => CustomerAccounts.Add(account));
    }

    public void Add(CustomerTransaction transaction) => Stage(() => CustomerTransactions.Add(transaction));

    public Task<IReadOnlyList<CustomerTransaction>> ListTransactionsAsync(Guid branchId, Guid customerId, DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CustomerTransaction>>(CustomerTransactions
            .Where(t => t.BranchId == branchId && t.CustomerId == customerId)
            .Where(t => (fromUtc is null || t.OccurredAt >= fromUtc) && (toUtc is null || t.OccurredAt < toUtc))
            .OrderBy(t => t.OccurredAt).ToList());

    public Task<IReadOnlyList<CustomerTransaction>> ListTransactionsForCustomersAsync(Guid branchId, IReadOnlyCollection<Guid> customerIds,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CustomerTransaction>>(CustomerTransactions
            .Where(t => t.BranchId == branchId && customerIds.Contains(t.CustomerId)).OrderBy(t => t.OccurredAt).ToList());

    public Task<CustomerTransaction?> GetByReferenceAsync(string referenceType, Guid referenceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(CustomerTransactions.FirstOrDefault(t => t.ReferenceType == referenceType && t.ReferenceId == referenceId));

    public void Add(CustomerPayment payment) => Stage(() => CustomerPayments.Add(payment));

    public void Add(CustomerPaymentVoid paymentVoid) => Stage(() => CustomerPaymentVoids.Add(paymentVoid));

    public Task<CustomerPayment?> GetPaymentAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(CustomerPayments.FirstOrDefault(p => p.Id == id));

    public Task<CustomerPaymentVoid?> GetPaymentVoidAsync(Guid paymentId, CancellationToken cancellationToken = default) =>
        Task.FromResult(CustomerPaymentVoids.FirstOrDefault(v => v.PaymentId == paymentId));

    public Task<IReadOnlyList<CustomerPayment>> ListPaymentsAsync(Guid branchId, Guid customerId, int take, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CustomerPayment>>(CustomerPayments.Where(p => p.BranchId == branchId && p.CustomerId == customerId)
            .OrderByDescending(p => p.OccurredAt).Take(take).ToList());
}
