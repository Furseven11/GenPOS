using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Tests;

internal sealed partial class FakeStore : IStockExpiryRepository
{
    public List<StockExpiry> Expiries { get; } = [];

    Task<StockExpiry?> IStockExpiryRepository.GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Expiries.FirstOrDefault(x => x.Id == id));

    Task<IReadOnlyList<StockExpiry>> IStockExpiryRepository.ListByDocumentAsync(Guid documentId, CancellationToken cancellationToken) =>
        Of(x => x.DocumentId == documentId && x.IsOpen);

    public async Task<IReadOnlyList<Guid>> ProductsUntilAsync(Guid branchId, DateOnly until, CancellationToken cancellationToken = default) =>
        (await Of(x => x.BranchId == branchId && x.IsOpen && !x.UsedUp && x.ExpiresOn <= until)).Select(x => x.ProductId).Distinct().ToList();

    public Task<IReadOnlyList<StockExpiry>> ListOpenAsync(Guid branchId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default) =>
        Of(x => x.BranchId == branchId && productIds.Contains(x.ProductId) && x.IsOpen && !x.UsedUp);

    public Task<IReadOnlyList<StockExpiry>> ListPastAsync(Guid branchId, IReadOnlyCollection<Guid> productIds, DateTimeOffset closedAfter, DateOnly from,
        CancellationToken cancellationToken = default) =>
        Of(x => x.BranchId == branchId && productIds.Contains(x.ProductId) && (x.ClosedAt > closedAfter || (x.IsOpen && x.UsedUp && x.ExpiresOn >= from)));

    public Task<decimal> ChangedSinceAsync(Guid branchId, Guid productId, BusinessArea area, DateTimeOffset after, CancellationToken cancellationToken = default) =>
        Task.FromResult(Movements.Where(m => m.BranchId == branchId && m.ProductId == productId && m.Area == area && m.OccurredAt > after).Sum(m => m.QuantityDelta.Value));

    public Task MarkUsedUpAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) => Task.CompletedTask; // tested with the real database

    public void Add(StockExpiry expiry) => Expiries.Add(expiry);

    private Task<IReadOnlyList<StockExpiry>> Of(Func<StockExpiry, bool> which) => Task.FromResult<IReadOnlyList<StockExpiry>>(Expiries.Where(which).ToList());
}
