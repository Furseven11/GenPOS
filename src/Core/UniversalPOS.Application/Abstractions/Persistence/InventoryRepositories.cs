using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Abstractions.Persistence;

public interface IStockRepository
{
    /// <summary>Includes a balance staged in the current unit of work.</summary>
    Task<StockBalance?> GetBalanceAsync(Guid branchId, Guid productId, CancellationToken cancellationToken = default);

    /// <summary>Balances of the store; all of them when <paramref name="productIds"/> is null.</summary>
    Task<IReadOnlyList<StockBalance>> ListBalancesAsync(Guid branchId, IReadOnlyCollection<Guid>? productIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StockMovement>> ListMovementsAsync(Guid branchId, Guid productId, int take, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StockMovement>> ListMovementsByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CostLot>> ListCostLotsByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    void Add(StockBalance balance);

    void Add(StockMovement movement);

    void Add(CostLot lot);
}

public interface IStockDocumentRepository
{
    Task<StockDocument?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Newest first. Drafts of every device of the store are local, so only this device's drafts exist here.</summary>
    Task<IReadOnlyList<StockDocument>> ListAsync(Guid branchId, bool includePosted, int take, CancellationToken cancellationToken = default);

    void Add(StockDocument document);

    /// <summary>Deletes a draft (drafts never left the device).</summary>
    void Remove(StockDocument draft);
}

/// <summary>Per-device running numbers for documents (not BIR invoice series).</summary>
public interface IDocumentNumberer
{
    /// <summary>Returns e.g. <c>DLV-1A2B3C4D-000012</c>. Must run inside the unit of work that saves the document.</summary>
    Task<string> NextAsync(Guid branchId, Guid deviceId, string documentType, CancellationToken cancellationToken = default);
}
