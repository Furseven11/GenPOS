using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Tests;

/// <summary>Inventory repositories and document numbering of the fake store.</summary>
internal sealed partial class FakeStore : IStockRepository, IStockDocumentRepository, IDocumentNumberer
{
    public List<StockBalance> Balances { get; } = [];
    public List<StockMovement> Movements { get; } = [];
    public List<CostLot> CostLots { get; } = [];
    public List<StockDocument> StockDocuments { get; } = [];
    public Dictionary<string, long> Sequences { get; } = [];

    public Task<StockBalance?> GetBalanceAsync(Guid branchId, Guid productId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Balances.FirstOrDefault(b => b.BranchId == branchId && b.ProductId == productId));

    public Task<IReadOnlyList<StockBalance>> ListBalancesAsync(Guid branchId, IReadOnlyCollection<Guid>? productIds,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StockBalance>>(Balances
            .Where(b => b.BranchId == branchId && (productIds is null || productIds.Contains(b.ProductId))).ToList());

    public Task<IReadOnlyList<StockMovement>> ListMovementsAsync(Guid branchId, Guid productId, int take, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StockMovement>>(Movements.Where(m => m.BranchId == branchId && m.ProductId == productId)
            .Reverse().Take(take).ToList());

    public Task<IReadOnlyList<StockMovement>> ListMovementsByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StockMovement>>(Movements.Where(m => m.DocumentId == documentId).ToList());

    public Task<IReadOnlyList<CostLot>> ListCostLotsByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CostLot>>(CostLots.Where(l => l.DocumentId == documentId).ToList());

    public void Add(StockBalance balance) => Stage(() => Balances.Add(balance));

    public void Add(StockMovement movement) => Stage(() => Movements.Add(movement));

    public void Add(CostLot lot) => Stage(() => CostLots.Add(lot));

    Task<StockDocument?> IStockDocumentRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(StockDocuments.FirstOrDefault(d => d.Id == id));

    Task<IReadOnlyList<StockDocument>> IStockDocumentRepository.ListAsync(Guid branchId, bool includePosted, int take,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StockDocument>>(StockDocuments
            .Where(d => d.BranchId == branchId && (includePosted || d.IsDraft))
            .Reverse().Take(take).ToList());

    public void Add(StockDocument document) => Stage(() => StockDocuments.Add(document));

    public void Remove(StockDocument draft) => Stage(() => StockDocuments.Remove(draft));

    public Task<string> NextAsync(Guid branchId, Guid deviceId, string documentType, CancellationToken cancellationToken = default)
    {
        var key = $"{deviceId:N}/{documentType}";
        var next = Sequences.GetValueOrDefault(key) + 1;
        Stage(() => Sequences[key] = next);
        return Task.FromResult($"{documentType}-{deviceId.ToString("N")[..8].ToUpperInvariant()}-{next:000000}");
    }
}
