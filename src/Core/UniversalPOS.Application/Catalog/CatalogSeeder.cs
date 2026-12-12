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
    IOutboxWriter outbox)
{
    /// <summary>Returns true when anything was created.</summary>
    public async Task<bool> EnsureAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var created = false;

        var existingUnits = await units.ListAsync(tenantId, ct);
        foreach (var (code, name, decimals) in DefaultUnits.All)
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

        return created;
    }
}
