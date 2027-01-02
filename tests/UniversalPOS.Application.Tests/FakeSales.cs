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

    Task<IReadOnlyList<Sale>> ISaleRepository.ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Sale>>(Sales.Where(s => ids.Contains(s.Id)).ToList());

    public void Add(SaleVoid saleVoid) => Stage(() => SaleVoids.Add(saleVoid));

    public List<SaleReturn> SaleReturns { get; } = [];

    public Task<IReadOnlyList<SaleVoid>> ListVoidsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SaleVoid>>(SaleVoids.Where(v => ids.Contains(v.Id)).ToList());

    public Task<IReadOnlyList<SaleReturn>> ListReturnsByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SaleReturn>>(SaleReturns.Where(r => ids.Contains(r.Id)).ToList());

    public void Add(SaleReturn saleReturn) => Stage(() => SaleReturns.Add(saleReturn));

    public Task<SaleReturn?> GetReturnAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(SaleReturns.FirstOrDefault(r => r.Id == id));

    public Task<IReadOnlyList<SaleReturn>> ListReturnsAsync(Guid saleId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SaleReturn>>(SaleReturns.Where(r => r.SaleId == saleId).OrderBy(r => r.OccurredAt).ToList());

    public Task<IReadOnlyList<SaleReturn>> ListReturnsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SaleReturn>>(SaleReturns.Where(r => r.BranchId == branchId && r.OccurredAt >= fromUtc && r.OccurredAt < toUtc)
            .OrderByDescending(r => r.OccurredAt).ToList());

    public Task<IReadOnlyList<Sale>> ListSpecialAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, string? typeCode,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Sale>>(Sales.Where(s => s.BranchId == branchId && s.SpecialDiscountType != null && s.Status == SaleStatus.Completed
                                                             && s.OccurredAt >= fromUtc && s.OccurredAt < toUtc
                                                             && (typeCode == null || s.SpecialDiscountType == typeCode))
            .OrderBy(s => s.OccurredAt).ToList());

    public Task<decimal> BnpcPurchasesAsync(IReadOnlyCollection<Guid> beneficiaryIds, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Sales.Where(s => s.BeneficiaryId is { } b && beneficiaryIds.Contains(b) && s.Status == SaleStatus.Completed
                                         && s.OccurredAt >= fromUtc && s.OccurredAt < toUtc)
            .SelectMany(s => s.Lines).Where(l => l.SpecialKind == Domain.Compliance.SpecialDiscountKind.Bnpc).Sum(l => l.Gross.Amount));

    Task<IReadOnlyList<HeldCart>> IHeldCartRepository.ListAsync(Guid deviceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HeldCart>>(HeldCarts.Where(h => h.DeviceId == deviceId).OrderBy(h => h.CreatedAt).ToList());

    Task<HeldCart?> IHeldCartRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(HeldCarts.FirstOrDefault(h => h.Id == id));

    public void Add(HeldCart cart) => Stage(() => HeldCarts.Add(cart));

    public void Remove(HeldCart cart) => Stage(() => HeldCarts.Remove(cart));

    Task<IReadOnlyList<PriceBreak>> IPriceBreakRepository.ListForProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PriceBreak>>(PriceBreaks.Where(b => productIds.Contains(b.ProductId)).ToList());

    Task<PriceBreak?> IPriceBreakRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(PriceBreaks.FirstOrDefault(b => b.Id == id));

    public void Add(PriceBreak priceBreak) => Stage(() => PriceBreaks.Add(priceBreak));

    Task<SalesSettings> ISalesSettingsRepository.GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(SalesSettingVersions.LastOrDefault(s => s.TenantId == tenantId).Settings ?? SalesSettings.Default);

    Task ISalesSettingsRepository.SaveAsync(Guid tenantId, SalesSettings settings, Guid? changedBy, CancellationToken cancellationToken)
    {
        Stage(() => SalesSettingVersions.Add((tenantId, settings)));
        return Task.CompletedTask;
    }
}
