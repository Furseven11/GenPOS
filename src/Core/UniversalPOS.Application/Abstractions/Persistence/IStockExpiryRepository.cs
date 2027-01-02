using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Abstractions.Persistence;

/// <summary>Expiration dates of stock (docs/SPRINT-51.md).</summary>
public interface IStockExpiryRepository
{
    /// <summary>To change it. Includes one staged in the current unit of work.</summary>
    Task<StockExpiry?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>To change them: the open ones a document brought in.</summary>
    Task<IReadOnlyList<StockExpiry>> ListByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>Products with something open, not used up, that expires on or before <paramref name="until"/>. One quick look-up.</summary>
    Task<IReadOnlyList<Guid>> ProductsUntilAsync(Guid branchId, DateOnly until, CancellationToken cancellationToken = default);

    /// <summary>Read-only: open and not used up. Includes what was staged in the current unit of work.</summary>
    Task<IReadOnlyList<StockExpiry>> ListOpenAsync(Guid branchId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default);

    /// <summary>Read-only: closed after <paramref name="closedAfter"/>, or used up with a date of <paramref name="from"/> or later.</summary>
    Task<IReadOnlyList<StockExpiry>> ListPastAsync(Guid branchId, IReadOnlyCollection<Guid> productIds, DateTimeOffset closedAfter, DateOnly from,
        CancellationToken cancellationToken = default);

    /// <summary>Sum of the saved stock changes after a moment.</summary>
    Task<decimal> ChangedSinceAsync(Guid branchId, Guid productId, BusinessArea area, DateTimeOffset after, CancellationToken cancellationToken = default);

    Task MarkUsedUpAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    void Add(StockExpiry expiry);
}
