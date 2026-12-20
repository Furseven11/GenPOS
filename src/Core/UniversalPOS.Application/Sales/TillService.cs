using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>Reads for the till: tiles, categories, scan lookup, cart pricing, "₱ amount" quantities. Needs sales.sell.</summary>
public sealed class TillService(
    IAuthorizationService authorization,
    CartPricer pricer,
    IProductRepository products,
    ICategoryRepository categories,
    IUnitRepository units,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    IPriceBreakRepository priceBreaks,
    IStockRepository stock,
    ISalesSettingsRepository salesSettings,
    IClock clock)
{
    public const int DefaultTileCount = 60;

    public async Task<PricedCart> PriceAsync(CartInput cart, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        return (await pricer.PriceAsync(actor, cart, cancellationToken)).Cart;
    }

    public async Task<decimal> QuantityForAmountAsync(Guid productId, Guid unitId, decimal amount, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        return await pricer.QuantityForAmountAsync(actor, productId, unitId, amount, cancellationToken);
    }

    /// <summary>The product and unit of a scanned barcode (a pack barcode gives the pack unit), or null.</summary>
    public async Task<(Guid ProductId, Guid UnitId)?> ScanAsync(string barcode, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        if (string.IsNullOrWhiteSpace(barcode))
        {
            return null;
        }

        var code = barcode.Trim().ToUpperInvariant();
        var product = await products.FindByBarcodeAsync(actor.TenantId, code, cancellationToken);
        if (product is not null)
        {
            return (product.Id, product.Barcodes.First(b => b.Code == code).UnitId);
        }

        // A typed SKU works like a barcode for the base unit.
        var bySku = await products.GetBySkuAsync(actor.TenantId, code, cancellationToken);
        return bySku is { IsActive: true } ? (bySku.Id, bySku.BaseUnitId) : null;
    }

    public async Task<IReadOnlyList<TillCategory>> ListCategoriesAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await categories.ListAsync(actor.TenantId, cancellationToken))
            .Where(c => c.IsActive && c.ParentId is null)
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new TillCategory(c.Id, c.Name))
            .ToList();
    }

    public async Task<IReadOnlyList<PaymentMethodSetting>> ListPaymentMethodsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await salesSettings.GetAsync(actor.TenantId, cancellationToken)).PaymentMethods.Where(m => m.Active).ToList();
    }

    /// <summary>Tiles for the search text and category (subcategories included), active products only, by name.</summary>
    public async Task<IReadOnlyList<TillTile>> ListTilesAsync(string? text, Guid? categoryId, int take = DefaultTileCount,
        CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        take = Math.Clamp(take, 1, 200);
        IReadOnlyList<Product> found;
        if (categoryId is { } catId)
        {
            var all = await categories.ListAsync(actor.TenantId, cancellationToken);
            var ids = new HashSet<Guid> { catId };
            foreach (var c in all.Where(c => c.ParentId == catId))
            {
                ids.Add(c.Id);
                foreach (var g in all.Where(x => x.ParentId == c.Id))
                {
                    ids.Add(g.Id);
                }
            }

            var list = new List<Product>();
            foreach (var id in ids)
            {
                list.AddRange(await products.SearchAsync(new ProductSearch(actor.TenantId, text, id, false, take), cancellationToken));
            }

            found = list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Take(take).ToList();
        }
        else
        {
            found = await products.SearchAsync(new ProductSearch(actor.TenantId, text, null, false, take), cancellationToken);
        }

        if (found.Count == 0)
        {
            return [];
        }

        var now = clock.UtcNow;
        var productIds = found.Select(p => p.Id).ToList();
        var unitMap = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id);
        var lists = await priceLists.ListAsync(actor.TenantId, cancellationToken);
        var defaultList = lists.FirstOrDefault(l => l.IsDefault);
        var storeList = lists.FirstOrDefault(l => l.BranchId == actor.BranchId);
        var priceRows = (await prices.ListForProductsAsync(productIds, cancellationToken)).ToLookup(p => (p.ProductId, p.UnitId));
        var breakRows = (await priceBreaks.ListForProductsAsync(productIds, cancellationToken)).ToLookup(b => (b.ProductId, b.UnitId));
        var balances = (await stock.ListBalancesAsync(actor.BranchId, productIds, cancellationToken)).ToDictionary(b => b.ProductId);

        return found.Select(p =>
            {
                var unit = unitMap.GetValueOrDefault(p.BaseUnitId);
                var price = defaultList is null ? null : PriceResolver.Resolve(priceRows[(p.Id, p.BaseUnitId)], defaultList.Id, storeList?.Id, now);

                // The hint shows the breaks of the largest pack that has any (e.g. sacks), else of the base unit.
                string? hint = null;
                if (defaultList is not null)
                {
                    foreach (var u in p.Units.OrderByDescending(u => u.QuantityInBase))
                    {
                        var active = PriceBreaks.InForce(breakRows[(p.Id, u.UnitId)].Where(b => b.PriceListId == defaultList.Id), now);
                        if (active.Count > 0)
                        {
                            hint = $"{unitMap.GetValueOrDefault(u.UnitId)?.Code} {CartPricer.BreakHint(active)}";
                            break;
                        }
                    }
                }

                string? onHand = null;
                var low = false;
                if (p.Type == ProductType.Stock)
                {
                    var b = balances.GetValueOrDefault(p.Id);
                    var qty = b?.OnHand.Value ?? 0m;
                    onHand = $"{qty.ToString("#,##0.###", CultureInfo.InvariantCulture)} {unit?.Code}";
                    low = StockBalance.StatusOf(qty, b?.ReorderLevel.Value ?? 0m) != StockStatus.InStock;
                }

                return new TillTile(p.Id, p.Sku, p.Name, p.BaseUnitId, unit?.Code ?? "?", price?.Amount.Amount, onHand, low, p.ImageFile, hint,
                    (unit?.DecimalPlaces ?? 0) > 0);
            })
            .ToList();
    }
}
