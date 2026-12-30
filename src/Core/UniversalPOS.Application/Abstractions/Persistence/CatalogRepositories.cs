using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Abstractions.Persistence;

public interface IUnitRepository
{
    Task<IReadOnlyList<UnitOfMeasure>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(UnitOfMeasure unit);
}

public interface ICategoryRepository
{
    Task<IReadOnlyList<Category>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(Category category);
}

public interface IBrandRepository
{
    Task<IReadOnlyList<Brand>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(Brand brand);
}

public interface ITaxRepository
{
    Task<IReadOnlyList<TaxCategory>> ListCategoriesAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TaxRate>> ListRatesAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(TaxCategory category);

    void Add(TaxRate rate);
}

public interface ITaxSettingsRepository
{
    Task<TaxSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task SaveAsync(Guid tenantId, TaxSettings settings, Guid? changedBy, CancellationToken cancellationToken = default);
}

public interface IPriceListRepository
{
    /// <summary>Includes lists staged in the current unit of work.</summary>
    Task<IReadOnlyList<PriceList>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(PriceList list);
}

public interface IPriceRepository
{
    Task<IReadOnlyList<ProductPrice>> ListForProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProductPrice>> ListForPriceListAsync(Guid priceListId, CancellationToken cancellationToken = default);

    void Add(ProductPrice price);
}

/// <param name="Text">SKU prefix or words contained in the name (accent- and case-insensitive).</param>
/// <param name="Type">Only products of this type (e.g. menu items, Sprint 08e); null = all.</param>
/// <summary>Product search. <paramref name="ExceptType"/> leaves one type out (the Sell till leaves menu items to the Carinderia till).</summary>
/// <param name="Area">Only the products one business lists; null = all.</param>
/// <param name="CategoryIds">Only products of these categories; <see cref="Guid.Empty"/> in it stands for products without a category.</param>
/// <param name="Branch">Only the products this branch sells; null = also those of other branches.</param>
/// <param name="ExceptArea">Leaves out products that already belong to this business.</param>
public sealed record ProductSearch(Guid TenantId, string? Text, Guid? CategoryId, bool IncludeInactive, int Take = 50, ProductType? Type = null,
    ProductType? ExceptType = null, AreaFilter? Area = null, BusinessArea ExceptArea = BusinessArea.None, IReadOnlyCollection<Guid>? CategoryIds = null,
    Guid? Branch = null);

public interface IProductRepository
{
    Task<Product?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Product?> GetBySkuAsync(Guid tenantId, string sku, CancellationToken cancellationToken = default);

    /// <summary>Categories that hold at least one active product of <paramref name="type"/> (any type when null), leaving out <paramref name="exceptType"/>, listed by <paramref name="area"/>.
    /// <see cref="Guid.Empty"/> is in the list when such a product has no category.</summary>
    Task<IReadOnlyList<Guid>> ListCategoryIdsAsync(Guid tenantId, ProductType? type, ProductType? exceptType, AreaFilter? area = null,
        CancellationToken cancellationToken = default, Guid? branch = null);

    /// <summary>The product that owns <paramref name="barcode"/> (exact, normalised code), if any.</summary>
    Task<Product?> FindByBarcodeAsync(Guid tenantId, string barcode, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Product>> SearchAsync(ProductSearch search, CancellationToken cancellationToken = default);

    /// <summary>The products with these ids (the till prices a cart in one read).</summary>
    Task<IReadOnlyList<Product>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>All products of the business (export and import matching).</summary>
    Task<IReadOnlyList<Product>> ListAllAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>The highest SKU made only of digits (at most 18), as a number; 0 when there is none.</summary>
    Task<long> MaxNumericSkuAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(Product product);
}
