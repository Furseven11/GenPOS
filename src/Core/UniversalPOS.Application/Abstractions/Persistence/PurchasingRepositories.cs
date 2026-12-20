using UniversalPOS.Domain.Expenses;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.Application.Abstractions.Persistence;

public interface ISupplierRepository
{
    /// <summary>Tracked, so changes are saved by the unit of work.</summary>
    Task<Supplier?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Supplier?> GetByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken = default);

    /// <summary>By name, code, contact or phone (contains, case-insensitive), by name. Inactive suppliers only when asked.</summary>
    Task<IReadOnlyList<Supplier>> SearchAsync(Guid tenantId, string? text, int take, bool includeInactive, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Supplier>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>The next free code of the form S0001 (staged suppliers included).</summary>
    Task<string> NextCodeAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(Supplier supplier);
}

/// <summary>What each store owes its suppliers: balances and the append-only ledger.</summary>
public interface ISupplierLedgerRepository
{
    /// <summary>Tracked (also one staged in the current unit of work).</summary>
    Task<SupplierAccount?> GetAccountAsync(Guid branchId, Guid supplierId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SupplierAccount>> ListAccountsAsync(Guid branchId, CancellationToken cancellationToken = default);

    /// <summary>The supplier's ledger at the store, oldest first.</summary>
    Task<IReadOnlyList<SupplierTransaction>> ListTransactionsAsync(Guid branchId, Guid supplierId, CancellationToken cancellationToken = default);

    /// <summary>Ledger lines of many suppliers at the store (aging), oldest first.</summary>
    Task<IReadOnlyList<SupplierTransaction>> ListTransactionsForSuppliersAsync(Guid branchId, IReadOnlyCollection<Guid> supplierIds,
        CancellationToken cancellationToken = default);

    Task<SupplierTransaction?> GetTransactionAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Lines that came from a document (a delivery) or reverse a line.</summary>
    Task<IReadOnlyList<SupplierTransaction>> ListByReferenceAsync(Guid referenceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SupplierTransaction>> ListReversalsAsync(Guid transactionId, CancellationToken cancellationToken = default);

    void Add(SupplierAccount account);

    void Add(SupplierTransaction transaction);
}

public interface IPurchaseOrderRepository
{
    /// <summary>Tracked, with lines.</summary>
    Task<PurchaseOrder?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The store's purchase orders, newest first; open ones only when asked.</summary>
    Task<IReadOnlyList<PurchaseOrder>> ListAsync(Guid branchId, bool openOnly, int take, CancellationToken cancellationToken = default);

    void Add(PurchaseOrder order);
}

public interface IExpenseRepository
{
    /// <summary>Tracked.</summary>
    Task<Expense?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The store's expenses spent in the store-local period (both days included), newest first.</summary>
    Task<IReadOnlyList<Expense>> ListAsync(Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>Which of these cash movements already have an expense (categorised drawer expenses).</summary>
    Task<IReadOnlySet<Guid>> ListLinkedMovementsAsync(IReadOnlyCollection<Guid> cashMovementIds, CancellationToken cancellationToken = default);

    void Add(Expense expense);
}

public interface IExpenseSettingsRepository
{
    Task<ExpenseSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task SaveAsync(Guid tenantId, ExpenseSettings settings, Guid? changedBy, CancellationToken cancellationToken = default);
}
