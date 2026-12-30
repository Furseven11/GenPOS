using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

/// <summary>Saved rows plus rows staged in the current unit of work (seeding happens in one transaction).</summary>
internal static class Staged
{
    public static async Task<IReadOnlyList<T>> ListAsync<T>(DbSet<T> set, Func<T, bool> local, IQueryable<T> query, Func<T, Guid> id,
        CancellationToken ct) where T : class
    {
        var saved = await query.ToListAsync(ct);
        var ids = saved.Select(id).ToHashSet();
        return [.. saved, .. set.Local.Where(x => local(x) && !ids.Contains(id(x)))];
    }
}

internal sealed class UnitRepository(LocalDbContext db) : IUnitRepository
{
    public Task<IReadOnlyList<UnitOfMeasure>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Staged.ListAsync(db.Units, u => u.TenantId == tenantId, db.Units.Where(u => u.TenantId == tenantId), u => u.Id, cancellationToken);

    public void Add(UnitOfMeasure unit) => db.Units.Add(unit);
}

internal sealed class CategoryRepository(LocalDbContext db) : ICategoryRepository
{
    public Task<IReadOnlyList<Category>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Staged.ListAsync(db.Categories, c => c.TenantId == tenantId, db.Categories.Where(c => c.TenantId == tenantId), c => c.Id,
            cancellationToken);

    public void Add(Category category) => db.Categories.Add(category);
}

internal sealed class BrandRepository(LocalDbContext db) : IBrandRepository
{
    public Task<IReadOnlyList<Brand>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Staged.ListAsync(db.Brands, x => x.TenantId == tenantId, db.Brands.Where(x => x.TenantId == tenantId), x => x.Id, cancellationToken);

    public void Add(Brand brand) => db.Brands.Add(brand);
}

internal sealed class TaxRepository(LocalDbContext db) : ITaxRepository
{
    public Task<IReadOnlyList<TaxCategory>> ListCategoriesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Staged.ListAsync(db.TaxCategories, x => x.TenantId == tenantId, db.TaxCategories.Where(x => x.TenantId == tenantId), x => x.Id,
            cancellationToken);

    public Task<IReadOnlyList<TaxRate>> ListRatesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Staged.ListAsync(db.TaxRates, x => x.TenantId == tenantId, db.TaxRates.Where(x => x.TenantId == tenantId), x => x.Id,
            cancellationToken);

    public void Add(TaxCategory category) => db.TaxCategories.Add(category);

    public void Add(TaxRate rate) => db.TaxRates.Add(rate);
}

internal sealed class PriceListRepository(LocalDbContext db) : IPriceListRepository
{
    public Task<IReadOnlyList<PriceList>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Staged.ListAsync(db.PriceLists, x => x.TenantId == tenantId, db.PriceLists.Where(x => x.TenantId == tenantId), x => x.Id,
            cancellationToken);

    public void Add(PriceList list) => db.PriceLists.Add(list);
}

internal sealed class PriceRepository(LocalDbContext db) : IPriceRepository
{
    public async Task<IReadOnlyList<ProductPrice>> ListForProductsAsync(IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        if (productIds.Count == 0)
        {
            return [];
        }

        var ids = productIds.ToList();
        return await db.ProductPrices.AsNoTracking().Where(p => ids.Contains(p.ProductId)).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProductPrice>> ListForPriceListAsync(Guid priceListId, CancellationToken cancellationToken = default) =>
        await db.ProductPrices.AsNoTracking().Where(p => p.PriceListId == priceListId).ToListAsync(cancellationToken);

    public void Add(ProductPrice price) => db.ProductPrices.Add(price);
}

internal sealed class ProductRepository(LocalDbContext db) : IProductRepository
{
    public async Task<Product?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Products.Local.FirstOrDefault(p => p.Id == id) // staged in this unit of work (sync download adds then prices)
        ?? await db.Products.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

    public async Task<Product?> GetBySkuAsync(Guid tenantId, string sku, CancellationToken cancellationToken = default) =>
        db.Products.Local.FirstOrDefault(p => p.TenantId == tenantId && p.Sku == sku)
        ?? await db.Products.FirstOrDefaultAsync(p => p.TenantId == tenantId && p.Sku == sku, cancellationToken);

    public async Task<Product?> FindByBarcodeAsync(Guid tenantId, string barcode, CancellationToken cancellationToken = default) =>
        db.Products.Local.FirstOrDefault(p => p.TenantId == tenantId && p.Barcodes.Any(b => b.Code == barcode))
        ?? await db.Products.FirstOrDefaultAsync(p => p.TenantId == tenantId && p.Barcodes.Any(b => b.Code == barcode), cancellationToken);

    public async Task<IReadOnlyList<Guid>> ListCategoryIdsAsync(Guid tenantId, ProductType? type, ProductType? exceptType, AreaFilter? area = null,
        CancellationToken cancellationToken = default, Guid? branch = null)
    {
        var q = db.Products.AsNoTracking().Where(p => p.TenantId == tenantId && p.IsActive);
        if (type is { } t)
        {
            q = q.Where(p => p.Type == t);
        }

        if (exceptType is { } x)
        {
            q = q.Where(p => p.Type != x);
        }

        if (area is not null)
        {
            q = q.Where(p => (p.Areas & area.Show) != 0 || (p.Areas & area.Active) == 0);
        }

        if (branch is { } branchId)
        {
            var key = Product.BranchKey(branchId);
            q = q.Where(p => p.SoldAtKey == null || p.SoldAtKey.Contains(key));
        }

        return await q.Select(p => p.CategoryId ?? Guid.Empty).Distinct().ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Product>> SearchAsync(ProductSearch search, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(search);
        var q = db.Products.AsNoTracking().Where(p => p.TenantId == search.TenantId);
        if (!search.IncludeInactive)
        {
            q = q.Where(p => p.IsActive);
        }

        if (search.CategoryId is { } categoryId)
        {
            q = q.Where(p => p.CategoryId == categoryId);
        }

        if (search.CategoryIds is { } categoryIds)
        {
            var none = categoryIds.Contains(Guid.Empty);
            q = q.Where(p => p.CategoryId == null ? none : categoryIds.Contains(p.CategoryId.Value));
        }

        if (search.Type is { } type)
        {
            q = q.Where(p => p.Type == type);
        }

        if (search.ExceptType is { } except)
        {
            q = q.Where(p => p.Type != except);
        }

        if (search.Area is { } area)
        {
            q = q.Where(p => (p.Areas & area.Show) != 0 || (p.Areas & area.Active) == 0);
        }

        if (search.ExceptArea is not BusinessArea.None and var notIn)
        {
            q = q.Where(p => (p.Areas & notIn) == 0);
        }

        if (search.Branch is { } branch)
        {
            var key = Product.BranchKey(branch);
            q = q.Where(p => p.SoldAtKey == null || p.SoldAtKey.Contains(key));
        }

        var text = CatalogText.SearchKey(search.Text);
        if (text.Length > 0)
        {
            // Every word must appear somewhere in the name, receipt name or SKU.
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                q = q.Where(p => p.SearchKey.Contains(word));
            }
        }

        return await q.OrderBy(p => p.Name).Take(search.Take).ToListAsync(cancellationToken);
    }

    public async Task<long> MaxNumericSkuAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var stored = await db.Products.AsNoTracking()
            .Where(p => p.TenantId == tenantId && p.Sku.Length <= 18 && !EF.Functions.Glob(p.Sku, "*[^0-9]*"))
            .OrderByDescending(p => p.Sku.Length).ThenByDescending(p => p.Sku)
            .Select(p => p.Sku).FirstOrDefaultAsync(cancellationToken);
        var max = long.TryParse(stored, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;
        foreach (var local in db.Products.Local.Where(p => p.TenantId == tenantId))
        {
            if (local.Sku.Length <= 18 && local.Sku.All(char.IsAsciiDigit)
                && long.TryParse(local.Sku, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var l) && l > max)
            {
                max = l;
            }
        }

        return max;
    }

    public async Task<IReadOnlyList<Product>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new List<Product>();
        foreach (var chunk in ids.Distinct().Chunk(500))
        {
            result.AddRange(await db.Products.AsNoTracking().Where(p => chunk.Contains(p.Id)).ToListAsync(cancellationToken));
        }

        return result;
    }

    public async Task<IReadOnlyList<Product>> ListAllAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.Products.Where(p => p.TenantId == tenantId).ToListAsync(cancellationToken);

    public void Add(Product product) => db.Products.Add(product);
}

/// <summary>Tax settings as versioned rows of <c>business_settings</c> (key "tax").</summary>
internal sealed class TaxSettingsRepository(LocalDbContext db, IIdGenerator ids, IClock clock) : ITaxSettingsRepository
{
    internal const string Key = "tax";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<TaxSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).MaxBy(s => s.Version);
        var rows = await db.BusinessSettings.AsNoTracking().Where(s => s.TenantId == tenantId && s.Key == Key).ToListAsync(cancellationToken);
        var current = staged ?? rows.Where(r => r.EffectiveFrom <= now).MaxBy(r => r.Version);
        return current is null
            ? TaxSettings.Default
            : JsonSerializer.Deserialize<TaxSettings>(current.Value, Json) ?? throw new InvalidOperationException("Corrupt tax settings.");
    }

    public async Task SaveAsync(Guid tenantId, TaxSettings settings, Guid? changedBy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var saved = await db.BusinessSettings.AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.Key == Key)
            .Select(s => (int?)s.Version)
            .MaxAsync(cancellationToken) ?? 0;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).Select(s => s.Version).DefaultIfEmpty(0).Max();
        var now = clock.UtcNow;
        db.BusinessSettings.Add(new BusinessSettingRecord
        {
            Id = ids.NewId(),
            TenantId = tenantId,
            Key = Key,
            Value = JsonSerializer.Serialize(settings, Json),
            Version = Math.Max(saved, staged) + 1,
            EffectiveFrom = now,
            CreatedAt = now,
            CreatedBy = changedBy,
        });
    }
}
