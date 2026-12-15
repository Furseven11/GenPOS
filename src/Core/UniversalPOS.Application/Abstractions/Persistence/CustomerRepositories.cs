using UniversalPOS.Domain.Customers;

namespace UniversalPOS.Application.Abstractions.Persistence;

public interface ICustomerRepository
{
    /// <summary>Tracked, so changes are saved by the unit of work.</summary>
    Task<Customer?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Customer?> GetByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken = default);

    /// <summary>By name, code or phone (contains, case-insensitive), by name. Inactive customers only when asked.</summary>
    Task<IReadOnlyList<Customer>> SearchAsync(Guid tenantId, string? text, int take, bool includeInactive, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Customer>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>The next free code of the form C0001 (highest numeric C-code + 1, staged customers included).</summary>
    Task<string> NextCodeAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(Customer customer);
}

/// <summary>Customer balances (per store), the append-only ledger and customer payments.</summary>
public interface ICustomerLedgerRepository
{
    /// <summary>Tracked; staged accounts of the current unit of work are found too.</summary>
    Task<CustomerAccount?> GetAccountAsync(Guid branchId, Guid customerId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CustomerAccount>> ListAccountsAsync(Guid branchId, CancellationToken cancellationToken = default);

    void Add(CustomerAccount account);

    void Add(CustomerTransaction transaction);

    /// <summary>Lines of one customer at one store, oldest first, optionally between two UTC times (to is exclusive).</summary>
    Task<IReadOnlyList<CustomerTransaction>> ListTransactionsAsync(Guid branchId, Guid customerId, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>All lines of the given customers at one store (for aging), oldest first.</summary>
    Task<IReadOnlyList<CustomerTransaction>> ListTransactionsForCustomersAsync(Guid branchId, IReadOnlyCollection<Guid> customerIds,
        CancellationToken cancellationToken = default);

    /// <summary>The first line that references this document (e.g. the charge of a sale).</summary>
    Task<CustomerTransaction?> GetByReferenceAsync(string referenceType, Guid referenceId, CancellationToken cancellationToken = default);

    void Add(CustomerPayment payment);

    void Add(CustomerPaymentVoid paymentVoid);

    /// <summary>Tracked.</summary>
    Task<CustomerPayment?> GetPaymentAsync(Guid id, CancellationToken cancellationToken = default);

    Task<CustomerPaymentVoid?> GetPaymentVoidAsync(Guid paymentId, CancellationToken cancellationToken = default);

    /// <summary>Payments of one customer at one store, newest first.</summary>
    Task<IReadOnlyList<CustomerPayment>> ListPaymentsAsync(Guid branchId, Guid customerId, int take, CancellationToken cancellationToken = default);
}
