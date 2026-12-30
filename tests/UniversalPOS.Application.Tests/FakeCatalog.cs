using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Tests;

/// <summary>Catalog repositories of the fake store.</summary>
internal sealed partial class FakeStore : IUnitRepository, ICategoryRepository, IBrandRepository, ITaxRepository, ITaxSettingsRepository,
    IPriceListRepository, IPriceRepository, IProductRepository
{
    public List<UnitOfMeasure> Units { get; } = [];
    public List<Category> Categories { get; } = [];
    public List<Brand> Brands { get; } = [];
    public List<TaxCategory> TaxCategories { get; } = [];
    public List<TaxRate> TaxRates { get; } = [];
    public List<(Guid TenantId, TaxSettings Settings)> TaxSettingVersions { get; } = [];
    public List<PriceList> PriceLists { get; } = [];
    public List<ProductPrice> Prices { get; } = [];
    public List<Product> Products { get; } = [];

    Task<IReadOnlyList<UnitOfMeasure>> IUnitRepository.ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<UnitOfMeasure>>(Units.Where(u => u.TenantId == tenantId).ToList());

    public void Add(UnitOfMeasure unit) => Stage(() => Units.Add(unit));

    Task<IReadOnlyList<Category>> ICategoryRepository.ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Category>>(Categories.Where(c => c.TenantId == tenantId).ToList());

    public void Add(Category category) => Stage(() => Categories.Add(category));

    Task<IReadOnlyList<Brand>> IBrandRepository.ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Brand>>(Brands.Where(b => b.TenantId == tenantId).ToList());

    public void Add(Brand brand) => Stage(() => Brands.Add(brand));

    public Task<IReadOnlyList<TaxCategory>> ListCategoriesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TaxCategory>>(TaxCategories.Where(t => t.TenantId == tenantId).ToList());

    public Task<IReadOnlyList<TaxRate>> ListRatesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TaxRate>>(TaxRates.Where(t => t.TenantId == tenantId).ToList());

    public void Add(TaxCategory category) => Stage(() => TaxCategories.Add(category));

    public void Add(TaxRate rate) => Stage(() => TaxRates.Add(rate));

    Task<TaxSettings> ITaxSettingsRepository.GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TaxSettingVersions.LastOrDefault(s => s.TenantId == tenantId).Settings ?? TaxSettings.Default);

    public Task SaveAsync(Guid tenantId, TaxSettings settings, Guid? changedBy, CancellationToken cancellationToken = default)
    {
        Stage(() => TaxSettingVersions.Add((tenantId, settings)));
        return Task.CompletedTask;
    }

    Task<IReadOnlyList<PriceList>> IPriceListRepository.ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PriceList>>(PriceLists.Where(l => l.TenantId == tenantId).ToList());

    public void Add(PriceList list) => Stage(() => PriceLists.Add(list));

    public Task<IReadOnlyList<ProductPrice>> ListForProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProductPrice>>(Prices.Where(p => productIds.Contains(p.ProductId)).ToList());

    public Task<IReadOnlyList<ProductPrice>> ListForPriceListAsync(Guid priceListId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProductPrice>>(Prices.Where(p => p.PriceListId == priceListId).ToList());

    public void Add(ProductPrice price) => Stage(() => Prices.Add(price));

    Task<Product?> IProductRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Products.FirstOrDefault(p => p.Id == id));

    public Task<IReadOnlyList<Product>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Product>>(Products.Where(p => ids.Contains(p.Id)).ToList());

    public Task<long> MaxNumericSkuAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Products.Where(p => p.TenantId == tenantId && p.Sku.Length <= 18 && p.Sku.All(char.IsAsciiDigit))
            .Select(p => long.Parse(p.Sku, System.Globalization.CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max());

    public Task<Product?> GetBySkuAsync(Guid tenantId, string sku, CancellationToken cancellationToken = default) =>
        Task.FromResult(Products.FirstOrDefault(p => p.TenantId == tenantId && p.Sku == sku));

    public Task<Product?> FindByBarcodeAsync(Guid tenantId, string barcode, CancellationToken cancellationToken = default) =>
        Task.FromResult(Products.FirstOrDefault(p => p.TenantId == tenantId && p.Barcodes.Any(b => b.Code == barcode)));

    public Task<IReadOnlyList<Guid>> ListCategoryIdsAsync(Guid tenantId, ProductType? type, ProductType? exceptType, AreaFilter? area = null,
        CancellationToken cancellationToken = default, Guid? branch = null) =>
        Task.FromResult<IReadOnlyList<Guid>>(Products
            .Where(p => p.TenantId == tenantId && p.IsActive && (branch is null || p.IsSoldAt(branch.Value)))
            .Where(p => (type is null || p.Type == type) && (exceptType is null || p.Type != exceptType) && area?.Includes(p.Areas) != false)
            .Select(p => p.CategoryId ?? Guid.Empty).Distinct().ToList());

    public Task<IReadOnlyList<Product>> SearchAsync(ProductSearch search, CancellationToken cancellationToken = default)
    {
        var text = search.Text is null ? null : CatalogText.SearchKey(search.Text);
        return Task.FromResult<IReadOnlyList<Product>>(Products
            .Where(p => p.TenantId == search.TenantId && (search.IncludeInactive || p.IsActive))
            .Where(p => search.CategoryId is null || p.CategoryId == search.CategoryId)
            .Where(p => search.CategoryIds is null || search.CategoryIds.Contains(p.CategoryId ?? Guid.Empty))
            .Where(p => search.Type is null || p.Type == search.Type)
            .Where(p => search.ExceptType is null || p.Type != search.ExceptType)
            .Where(p => search.Area?.Includes(p.Areas) != false && (p.Areas & search.ExceptArea) == 0)
            .Where(p => search.Branch is null || p.IsSoldAt(search.Branch.Value))
            .Where(p => string.IsNullOrEmpty(text) || p.SearchKey.Contains(text, StringComparison.Ordinal))
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Take(search.Take)
            .ToList());
    }

    public Task<IReadOnlyList<Product>> ListAllAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Product>>(Products.Where(p => p.TenantId == tenantId).ToList());

    public void Add(Product product) => Stage(() => Products.Add(product));
}
