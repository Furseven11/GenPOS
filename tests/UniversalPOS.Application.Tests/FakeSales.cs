using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Sales repositories of the fake store.</summary>
internal sealed partial class FakeStore : ISaleRepository, IHeldCartRepository, IPriceBreakRepository, ISalesSettingsRepository
{
    public List<Sale> Sales { get; } = [];
    public List<SaleVoid> SaleVoids { get; } = [];
    public List<HeldCart> HeldCarts { get; } = [];
    public List<PriceBreak> PriceBreaks { get; } = [];
    public List<(Guid TenantId, SalesSettings Settings)> SalesSettingVersions { get; } = [];

    Task<Sale?> ISaleRepository.GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Sales.FirstOrDefault(s => s.Id == id));

    public Task<IReadOnlyList<Sale>> ListAsync(SaleListQuery query, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Sale>>(Sales
            .Where(s => s.BranchId == query.BranchId && s.OccurredAt >= query.FromUtc && s.OccurredAt < query.ToUtc)
            .Where(s => query.UserId is null || s.UserId == query.UserId)
            .OrderByDescending(s => s.OccurredAt).Take(query.Take).ToList());

    public Task<SaleVoid?> GetVoidAsync(Guid saleId, CancellationToken cancellationToken = default) =>
        Task.FromResult(SaleVoids.FirstOrDefault(v => v.SaleId == saleId));

    public void Add(Sale sale) => Stage(() => Sales.Add(sale));

    public void Add(SaleVoid saleVoid) => Stage(() => SaleVoids.Add(saleVoid));

    Task<IReadOnlyList<HeldCart>> IHeldCartRepository.ListAsync(Guid deviceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HeldCart>>(HeldCarts.Where(h => h.DeviceId == deviceId).OrderBy(h => h.CreatedAt).ToList());

    Task<HeldCart?> IHeldCartRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(HeldCarts.FirstOrDefault(h => h.Id == id));

    public void Add(HeldCart cart) => Stage(() => HeldCarts.Add(cart));

    public void Remove(HeldCart cart) => Stage(() => HeldCarts.Remove(cart));

    Task<IReadOnlyList<PriceBreak>> IPriceBreakRepository.ListForProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PriceBreak>>(PriceBreaks.Where(b => productIds.Contains(b.ProductId)).ToList());

    public void Add(PriceBreak priceBreak) => Stage(() => PriceBreaks.Add(priceBreak));

    Task<SalesSettings> ISalesSettingsRepository.GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(SalesSettingVersions.LastOrDefault(s => s.TenantId == tenantId).Settings ?? SalesSettings.Default);

    Task ISalesSettingsRepository.SaveAsync(Guid tenantId, SalesSettings settings, Guid? changedBy, CancellationToken cancellationToken)
    {
        Stage(() => SalesSettingVersions.Add((tenantId, settings)));
        return Task.CompletedTask;
    }
}
