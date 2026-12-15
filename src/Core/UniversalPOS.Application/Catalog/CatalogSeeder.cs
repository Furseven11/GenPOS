using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Catalog;

/// <summary>
/// Creates the catalog configuration a business needs before its first product: default units, tax categories with
/// their first rate, the default price list and tax settings. Idempotent; must run inside a unit of work. Seeded rows
/// get <see cref="SeedIds"/> so every device of the business creates the same rows.
/// </summary>
public sealed class CatalogSeeder(
    IUnitRepository units,
    ITaxRepository taxes,
    IPriceListRepository priceLists,
    ITaxSettingsRepository taxSettings,
    ICategoryRepository categories,
    IBrandRepository brands,
    IAppSettingsRepository appSettings,
    IOutboxWriter outbox)
{
    /// <summary>App setting that records which version of <see cref="BuiltInCatalog"/> brands and categories was added.</summary>
    public const string BuiltInListsVersionKey = "catalog.builtin_lists_version";

    /// <summary>Raise when <see cref="BuiltInCatalog"/> gains brands or categories that existing installs should get.</summary>
    public const int BuiltInListsVersion = 1;

    /// <summary>Returns true when anything was created.</summary>
    public async Task<bool> EnsureAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var created = false;

        var existingUnits = await units.ListAsync(tenantId, ct);
        foreach (var (code, name, decimals) in DefaultUnits.All.Concat(BuiltInCatalog.ExtraUnits))
        {
            if (existingUnits.Any(u => u.Code == code))
            {
                continue;
            }

            var unit = new UnitOfMeasure(SeedIds.For(tenantId, "unit:" + code), tenantId, code, name, decimals, now);
            units.Add(unit);
            await outbox.EnqueueAsync(CatalogEvents.UnitUpserted, "unit", unit.Id, CatalogPayloads.Unit(unit), ct);
            created = true;
        }

        var existingTax = await taxes.ListCategoriesAsync(tenantId, ct);
        foreach (var (code, name, kind, rate, from) in DefaultTaxCategories.All)
        {
            if (existingTax.Any(t => t.Code == code))
            {
                continue;
            }

            var category = new TaxCategory(SeedIds.For(tenantId, "tax:" + code), tenantId, code, name, kind, now);
            var firstRate = new TaxRate(SeedIds.For(tenantId, "tax-rate:" + code + ":1"), tenantId, category.Id, rate, from, now);
            taxes.Add(category);
            taxes.Add(firstRate);
            await outbox.EnqueueAsync(CatalogEvents.TaxCategoryCreated, "tax_category", category.Id,
                new { category.Id, category.TenantId, category.Code, category.Name, Kind = category.Kind.ToString() }, ct);
            await outbox.EnqueueAsync(CatalogEvents.TaxRateAdded, "tax_rate", firstRate.Id,
                new { firstRate.Id, firstRate.TenantId, firstRate.TaxCategoryId, firstRate.Rate, firstRate.EffectiveFrom }, ct);
            created = true;
        }

        var lists = await priceLists.ListAsync(tenantId, ct);
        if (!lists.Any(l => l.IsDefault))
        {
            var list = new PriceList(SeedIds.For(tenantId, "price-list:default"), tenantId, PriceList.DefaultCode, "Default prices",
                null, now);
            priceLists.Add(list);
            await outbox.EnqueueAsync(CatalogEvents.PriceListCreated, "price_list", list.Id,
                new { list.Id, list.TenantId, list.Code, list.Name, list.BranchId }, ct);
            await taxSettings.SaveAsync(tenantId, TaxSettings.Default, null, ct);
            created = true;
        }

        created |= await EnsureBuiltInListsAsync(tenantId, now, ct);
        return created;
    }

    /// <summary>
    /// Adds the built-in brands and categories once per <see cref="BuiltInListsVersion"/>. Rows get fixed IDs (same on
    /// every device); a name the business already has is skipped, and a row the user hid or renamed is never re-added.
    /// </summary>
    private async Task<bool> EnsureBuiltInListsAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var stored = int.TryParse(await appSettings.GetAsync(BuiltInListsVersionKey, ct), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
        if (stored >= BuiltInListsVersion)
        {
            return false;
        }

        var created = false;
        var existingCategories = await categories.ListAsync(tenantId, ct);
        var categoryIds = existingCategories.Select(c => c.Id).ToHashSet();
        var categoryNames = existingCategories.Select(c => (c.ParentId, Name: c.Name.ToUpperInvariant())).ToHashSet();
        foreach (var (name, children) in BuiltInCatalog.Categories)
        {
            var parentId = SeedIds.For(tenantId, "category:" + name);
            var parent = existingCategories.FirstOrDefault(c => c.Id == parentId)
                ?? existingCategories.FirstOrDefault(c => c.ParentId is null && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            if (parent is null)
            {
                parent = new Category(parentId, tenantId, name, null, now);
                categories.Add(parent);
                await outbox.EnqueueAsync(CatalogEvents.CategoryUpserted, "category", parent.Id, CatalogPayloads.Category(parent), ct);
                created = true;
            }

            foreach (var child in children)
            {
                var childId = SeedIds.For(tenantId, "category:" + name + "/" + child);
                if (categoryIds.Contains(childId) || categoryNames.Contains((parent.Id, child.ToUpperInvariant())))
                {
                    continue;
                }

                var category = new Category(childId, tenantId, child, parent, now);
                categories.Add(category);
                await outbox.EnqueueAsync(CatalogEvents.CategoryUpserted, "category", category.Id, CatalogPayloads.Category(category), ct);
                created = true;
            }
        }

        var existingBrands = await brands.ListAsync(tenantId, ct);
        var brandIds = existingBrands.Select(b => b.Id).ToHashSet();
        var brandNames = existingBrands.Select(b => b.Name.ToUpperInvariant()).ToHashSet();
        foreach (var name in BuiltInCatalog.Brands)
        {
            var id = SeedIds.For(tenantId, "brand:" + name);
            if (brandIds.Contains(id) || !brandNames.Add(name.ToUpperInvariant()))
            {
                continue;
            }

            var brand = new Brand(id, tenantId, name, now);
            brands.Add(brand);
            await outbox.EnqueueAsync(CatalogEvents.BrandUpserted, "brand", brand.Id, CatalogPayloads.Brand(brand), ct);
            created = true;
        }

        await appSettings.SetAsync(BuiltInListsVersionKey, BuiltInListsVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        return created;
    }
}
