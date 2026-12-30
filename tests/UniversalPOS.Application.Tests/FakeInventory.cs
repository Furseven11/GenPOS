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

    public async Task<StockQueryResult> QueryStockAsync(StockQuery query, CancellationToken cancellationToken = default)
    {
        var words = Domain.Catalog.CatalogText.SearchKey(query.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var items = (await ListStockItemsAsync(query.TenantId, null, cancellationToken, query.BranchId))
            .Where(i => query.CategoryIds is null || query.CategoryIds.Contains(i.CategoryId ?? Guid.Empty))
            .Where(i => query.Area?.Includes(i.Areas) != false)
            .Where(i => words.All(w => Products.Single(p => p.Id == i.ProductId).SearchKey.Contains(w, StringComparison.Ordinal)))
            .Select(i =>
            {
                var b = Balances.FirstOrDefault(x => x.BranchId == query.BranchId && x.ProductId == i.ProductId
                    && (query.Area is not { } a || x.Area == Domain.Catalog.ServiceRules.Place(a.Show, i.Areas, a.Active)));
                return new StockQueryRow(i, b?.OnHand.Value ?? 0m, b?.AverageCost.Amount ?? 0m, b?.Value.Amount ?? 0m, b?.ReorderLevel.Value ?? 0m);
            })
            .ToList();
        var status = items.Select(r => (Row: r, Status: StockBalance.StatusOf(r.OnHand, r.ReorderLevel))).ToList();
        var matching = status.Where(x => query.Status switch
            {
                StockStatusFilter.Low => x.Status == StockStatus.Low,
                StockStatusFilter.Out => x.Status == StockStatus.Out,
                StockStatusFilter.LowOrOut => x.Status != StockStatus.InStock,
                _ => true,
            })
            .OrderBy(x => !query.LowFirst ? 0 : x.Status == StockStatus.Out ? 0 : x.Status == StockStatus.Low ? 1 : 2)
            .Select(x => x.Row)
            .ToList();
        return new StockQueryResult(matching.Take(query.Take).ToList(), matching.Count, status.Count(x => x.Status == StockStatus.Low),
            status.Count(x => x.Status == StockStatus.Out), items.Sum(r => r.Value));
    }

    public Task<IReadOnlyList<StockItem>> ListStockItemsAsync(Guid tenantId, IReadOnlyCollection<Guid>? productIds,
        CancellationToken cancellationToken = default, Guid? branch = null) =>
        Task.FromResult<IReadOnlyList<StockItem>>(Products
            .Where(p => p.TenantId == tenantId && p.IsActive && p.Type == Domain.Catalog.ProductType.Stock)
            .Where(p => productIds is null || productIds.Contains(p.Id))
            .Where(p => branch is null || p.IsSoldAt(branch.Value) || Balances.Any(b => b.BranchId == branch && b.ProductId == p.Id && b.OnHand.Value != 0))
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p =>
            {
                var pack = p.Units.Where(u => u.UnitId != p.BaseUnitId).MaxBy(u => u.QuantityInBase.Value);
                return new StockItem(p.Id, p.Sku, p.Name, p.BaseUnitId, p.CategoryId, pack?.UnitId, pack?.QuantityInBase.Value ?? 0m, p.Areas);
            })
            .ToList());

    private readonly List<StockBalance> _stagedBalances = [];

    /// <summary>Includes balances staged in the current unit of work, like the real repository.</summary>
    public Task<StockBalance?> GetBalanceAsync(Guid branchId, Guid productId, Domain.Catalog.BusinessArea area, CancellationToken cancellationToken = default) =>
        Task.FromResult(Balances.Concat(_stagedBalances).FirstOrDefault(b => b.BranchId == branchId && b.ProductId == productId && b.Area == area));

    public Task<IReadOnlyList<StockBalance>> ListBalancesAsync(Guid branchId, IReadOnlyCollection<Guid>? productIds,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StockBalance>>(Balances
            .Where(b => b.BranchId == branchId && (productIds is null || productIds.Contains(b.ProductId))).ToList());

    public Task<IReadOnlyList<StockMovement>> ListMovementsAsync(Guid branchId, Guid productId, Domain.Catalog.BusinessArea? area, int take, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StockMovement>>(Movements.Where(m => m.BranchId == branchId && m.ProductId == productId && (area is null || m.Area == area))
            .Reverse().Take(take).ToList());

    public Task<IReadOnlyList<StockMovement>> ListMovementsByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StockMovement>>(Movements.Where(m => m.DocumentId == documentId).ToList());

    public Task<IReadOnlyList<CostLot>> ListCostLotsByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CostLot>>(CostLots.Where(l => l.DocumentId == documentId).ToList());

    public void Add(StockBalance balance)
    {
        _stagedBalances.Add(balance);
        Stage(() =>
        {
            _stagedBalances.Remove(balance);
            Balances.Add(balance);
        });
    }

    public void Add(StockMovement movement) => Stage(() => Movements.Add(movement));

    public void Add(CostLot lot) => Stage(() => CostLots.Add(lot));

    Task<StockDocument?> IStockDocumentRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(StockDocuments.FirstOrDefault(d => d.Id == id));

    Task<IReadOnlyList<StockDocument>> IStockDocumentRepository.ListAsync(Guid branchId, bool includePosted, int take,
        Domain.Catalog.AreaFilter? area, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StockDocument>>(StockDocuments
            .Where(d => d.BranchId == branchId && (includePosted || d.IsDraft))
            .Where(d => area is null || d.Lines.Count == 0 || d.Lines.Any(l => area.Includes(Products.Single(p => p.Id == l.ProductId).Areas)))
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
