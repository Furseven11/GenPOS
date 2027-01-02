using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Application.Catalog;

/// <summary>A scanned barcode resolved to what the till needs.</summary>
public sealed record PriceCheckResult(
    Guid ProductId,
    string Sku,
    string Name,
    string ReceiptName,
    Guid UnitId,
    string UnitCode,
    decimal QuantityInBase,
    decimal? Price,
    PriceSource? PriceSource,
    TaxKind TaxKind,
    decimal TaxRate,
    bool IsActive);

public sealed record ProductListItem(Guid Id, string Sku, string Name, string UnitCode, decimal? Price, bool IsActive,
    BusinessArea Areas = BusinessArea.Store);

/// <param name="StoreList">Only this branch.</param>
public sealed record ScheduledPrice(decimal? Amount, DateTimeOffset EffectiveFrom, bool StoreList);

/// <param name="Price">Price in force at this store now.</param>
/// <param name="DefaultPrice">Price in force in all branches now: the service's own, else the first price.</param>
/// <param name="StorePrice">This store's own price in force now, if any (the service's own, else the branch's).</param>
public sealed record ProductUnitDetails(
    Guid UnitId,
    string UnitCode,
    string UnitName,
    decimal QuantityInBase,
    bool IsBase,
    decimal? Price,
    decimal? DefaultPrice,
    decimal? StorePrice,
    IReadOnlyList<ScheduledPrice> Scheduled);

public sealed record ProductBarcodeDetails(string Code, Guid UnitId, string UnitCode);

/// <param name="Service">The service these prices are of (docs/SPRINT-39.md).</param>
/// <param name="OwnPrice">A price typed for this service counts for this service only.</param>
public sealed record ProductDetails(
    Guid Id,
    string Sku,
    string Name,
    string ReceiptName,
    ProductType Type,
    Guid BaseUnitId,
    Guid TaxCategoryId,
    Guid? CategoryId,
    Guid? BrandId,
    bool AllowPriceOverride,
    bool IsActive,
    IReadOnlyList<ProductUnitDetails> Units,
    IReadOnlyList<ProductBarcodeDetails> Barcodes,
    string? ImageFile = null,
    bool ScPwdQualified = false,
    bool Bnpc = false,
    bool Returnable = true,
    Domain.Gadgets.SerialTracking SerialTracking = Domain.Gadgets.SerialTracking.None,
    string? Specs = null,
    Domain.Gadgets.WarrantyTerms? Warranty = null,
    BusinessArea Areas = BusinessArea.Store,
    BusinessArea Service = BusinessArea.Store,
    bool OwnPrice = false)
{
    /// <summary>Serial numbers, specs and warranty are asked for Computers and gadgets items only, or where an item already has them.</summary>
    public bool AsksGadgetDetails => Areas.HasFlag(BusinessArea.Gadgets) || SerialTracking != Domain.Gadgets.SerialTracking.None
        || !string.IsNullOrEmpty(Specs) || Warranty is not null;
}

/// <summary>Menu items apart from the goods and supplies a store counts.</summary>
public enum ProductKind
{
    Any = 0,
    MenuItems = 1,
    Goods = 2,
}

/// <summary>Reads for the product screens and the till: scan lookup, search, details. Any signed-in user.</summary>
public sealed class ProductLookup(
    IAuthorizationService authorization,
    IProductRepository products,
    IUnitRepository units,
    ITaxRepository taxes,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    BusinessAreas areas,
    ICategoryRepository categories,
    IClock clock)
{
    /// <param name="anywhere">Also a product that this branch doesn't sell (goods that arrive or are counted); otherwise that is said.</param>
    public async Task<PriceCheckResult?> FindByBarcodeAsync(string barcode, CancellationToken cancellationToken = default,
        BusinessArea? service = null, bool anywhere = false)
    {
        var actor = authorization.RequireSignedIn();
        if (string.IsNullOrWhiteSpace(barcode))
        {
            return null;
        }

        var code = barcode.Trim().ToUpperInvariant();
        var product = await products.FindByBarcodeAsync(actor.TenantId, code, cancellationToken);
        if (product is null)
        {
            return null;
        }

        if (!anywhere)
        {
            EnsureSoldHere(actor, product);
        }

        var unitId = product.Barcodes.First(b => b.Code == code).UnitId;
        var unitList = await units.ListAsync(actor.TenantId, cancellationToken);
        var (book, active) = await BookAsync(actor, cancellationToken);
        var productPrices = await prices.ListForProductsAsync([product.Id], cancellationToken);
        var now = clock.UtcNow;
        var resolved = book.Resolve(productPrices.Where(p => p.UnitId == unitId), ServiceRules.Place(service, product.Areas, active), now);
        var (kind, rate) = await TaxOfAsync(actor.TenantId, product.TaxCategoryId, now, cancellationToken);
        return new PriceCheckResult(product.Id, product.Sku, product.Name, product.ReceiptName, unitId,
            product.UnitLabel(unitId, unitList.ToDictionary(u => u.Id)), product.QuantityInBase(unitId).Value,
            resolved?.Amount.Amount, resolved?.Source, kind, rate, product.IsActive);
    }

    /// <summary>Every service works with its own items (docs/SPRINT-44.md): why this one can't be used on a screen of <paramref name="service"/>; null = it can.</summary>
    public async Task<string?> NotHereAsync(Guid productId, BusinessArea? service, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        if (await areas.FilterAsync(actor.TenantId, service, cancellationToken) is not { } here
            || await products.GetAsync(productId, cancellationToken) is not { } product || product.TenantId != actor.TenantId || here.Includes(product.Areas))
        {
            return null;
        }

        var there = string.Join(" and ", BusinessAreas.Each(product.Areas & here.Active).Select(BusinessAreas.Title));
        var title = BusinessAreas.Title(service!.Value);
        return $"{product.Name} is in {there}, not in {title}. If {title} uses it too, add it there first with \"Use an item from another service\".";
    }

    /// <summary>The owner chooses on the portal which branches sell a product (docs/SPRINT-44.md).</summary>
    internal static void EnsureSoldHere(Actor actor, Product product)
    {
        if (!product.IsSoldAt(actor.BranchId))
        {
            throw new ValidationException($"{product.Name} is not sold at this branch. The owner can add this branch to it on the portal.");
        }
    }

    /// <param name="categoryId">The category with its subcategories; <see cref="CategoryTree.NoCategory"/> = products without one.</param>
    /// <param name="area">Only what this business lists; null = every product.</param>
    /// <param name="kind">Only menu items, or only everything else (supplies and goods).</param>
    /// <param name="exceptArea">Leaves out what already belongs to this business (to bring in existing products).</param>
    /// <param name="stockOnly">Only counted items, for the stock screens.</param>
    public async Task<IReadOnlyList<ProductListItem>> SearchAsync(string? text, Guid? categoryId = null, bool includeInactive = false,
        int take = 50, CancellationToken cancellationToken = default, BusinessArea? area = null, ProductKind kind = ProductKind.Any,
        BusinessArea exceptArea = BusinessArea.None, bool stockOnly = false)
    {
        var actor = authorization.RequireSignedIn();
        IReadOnlyCollection<Guid>? categoryIds = categoryId is { } category
            ? CategoryTree.WithDescendants(await categories.ListAsync(actor.TenantId, cancellationToken), category) : null;
        var found = await products.SearchAsync(new ProductSearch(actor.TenantId, text, null, includeInactive, Math.Clamp(take, 1, 500),
                stockOnly ? ProductType.Stock : kind == ProductKind.MenuItems ? ProductType.Menu : null, kind == ProductKind.Goods ? ProductType.Menu : null,
                await areas.FilterAsync(actor.TenantId, area, cancellationToken), exceptArea, categoryIds, actor.BranchId),
            cancellationToken);
        if (found.Count == 0)
        {
            return [];
        }

        var unitList = await units.ListAsync(actor.TenantId, cancellationToken);
        var (book, active) = await BookAsync(actor, cancellationToken);
        var productPrices = (await prices.ListForProductsAsync(found.Select(p => p.Id).ToList(), cancellationToken))
            .ToLookup(p => (p.ProductId, p.UnitId));
        var now = clock.UtcNow;
        return found.Select(p => new ProductListItem(p.Id, p.Sku, p.Name,
                unitList.FirstOrDefault(u => u.Id == p.BaseUnitId)?.Code ?? "?",
                book.Resolve(productPrices[(p.Id, p.BaseUnitId)], ServiceRules.Place(area, p.Areas, active), now)?.Amount.Amount,
                p.IsActive, p.Areas))
            .ToList();
    }

    /// <summary>Labels for several products (product list "Print labels"); unknown ids are skipped.</summary>
    public async Task<IReadOnlyList<ProductLabel>> LabelsAsync(IReadOnlyList<Guid> productIds, CancellationToken cancellationToken = default,
        BusinessArea? service = null)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        var result = new List<ProductLabel>();
        foreach (var id in productIds.Distinct())
        {
            try
            {
                result.Add(ProductLabels.From(await GetDetailsAsync(id, cancellationToken, service)));
            }
            catch (ValidationException)
            {
                // Removed or from another business: nothing to print.
            }
        }

        return result;
    }

    /// <param name="service">The service the product is open in; null = its first service.</param>
    public async Task<ProductDetails> GetDetailsAsync(Guid productId, CancellationToken cancellationToken = default, BusinessArea? service = null)
    {
        var actor = authorization.RequireSignedIn();
        var product = await products.GetAsync(productId, cancellationToken);
        if (product is null || product.TenantId != actor.TenantId)
        {
            throw new ValidationException("Product not found.");
        }

        var unitList = await units.ListAsync(actor.TenantId, cancellationToken);
        var unitMap = unitList.ToDictionary(u => u.Id);
        var (book, active) = await BookAsync(actor, cancellationToken);
        var place = ServiceRules.Place(service, product.Areas, active);
        PriceList?[] everywhere = [book.Of(place, false), book.Default];
        PriceList?[] here = [book.Of(place, true), book.Store];
        var productPrices = await prices.ListForProductsAsync([product.Id], cancellationToken);
        var now = clock.UtcNow;

        var unitDetails = product.Units
            .OrderBy(u => u.QuantityInBase)
            .Select(u =>
            {
                var unit = unitList.FirstOrDefault(x => x.Id == u.UnitId);
                var forUnit = productPrices.Where(p => p.UnitId == u.UnitId).ToList();
                var resolved = book.Resolve(forUnit, place, now);
                decimal? Now(PriceList?[] lists) => lists.Select(l => l is null ? null : PriceResolver.InForce(forUnit, l.Id, now)?.Amount?.Amount)
                    .FirstOrDefault(a => a is not null);
                IEnumerable<ScheduledPrice> Later(PriceList?[] lists, bool store) => lists.Where(l => l is not null)
                    .SelectMany(l => PriceResolver.Scheduled(forUnit, l!.Id, now)).Select(p => new ScheduledPrice(p.Amount?.Amount, p.EffectiveFrom, store));
                var (defaultNow, storeNow) = (Now(everywhere), Now(here));
                if (storeNow is not null && resolved?.Source == PriceSource.ServiceList)
                {
                    storeNow = null; // the service's own price goes before the branch's plain one
                }

                List<ScheduledPrice> scheduled = [.. Later(everywhere, false), .. Later(here, true)];

                return new ProductUnitDetails(u.UnitId, product.UnitLabel(u.UnitId, unitMap), unit?.Name ?? "?", u.QuantityInBase.Value,
                    u.UnitId == product.BaseUnitId, resolved?.Amount.Amount, defaultNow, storeNow,
                    scheduled.OrderBy(s => s.EffectiveFrom).ToList());
            })
            .ToList();

        var barcodes = product.Barcodes
            .Select(b => new ProductBarcodeDetails(b.Code, b.UnitId, product.UnitLabel(b.UnitId, unitMap)))
            .OrderBy(b => b.Code, StringComparer.Ordinal)
            .ToList();

        return new ProductDetails(product.Id, product.Sku, product.Name, product.ReceiptName, product.Type, product.BaseUnitId,
            product.TaxCategoryId, product.CategoryId, product.BrandId, product.AllowPriceOverride, product.IsActive, unitDetails, barcodes,
            product.ImageFile, product.ScPwdQualified, product.Bnpc, product.Returnable, product.SerialTracking, product.Specs, product.Warranty,
            product.Areas, place, productPrices.GroupBy(p => p.UnitId).Any(g => book.KeepsServicePrices(g, product.Areas, active)));
    }

    private async Task<(PriceBook Book, BusinessArea Active)> BookAsync(Actor actor, CancellationToken ct) =>
        (new PriceBook(await priceLists.ListAsync(actor.TenantId, ct), actor.BranchId), await areas.ActiveAsync(actor.TenantId, ct));

    private async Task<(TaxKind Kind, decimal Rate)> TaxOfAsync(Guid tenantId, Guid taxCategoryId, DateTimeOffset now, CancellationToken ct)
    {
        var category = (await taxes.ListCategoriesAsync(tenantId, ct)).FirstOrDefault(t => t.Id == taxCategoryId);
        var rate = TaxRate.InForce((await taxes.ListRatesAsync(tenantId, ct)).Where(r => r.TaxCategoryId == taxCategoryId), now);
        return (category?.Kind ?? TaxKind.Vat, rate?.Rate ?? 0m);
    }
}
