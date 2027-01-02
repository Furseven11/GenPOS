using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Portal;

/// <summary>A unit of the business as the server holds it.</summary>
public sealed record PortalUnit(Guid Id, string Code, string Name, int DecimalPlaces, bool IsActive)
{
    /// <summary>What people read: the code, or "SACK 25 KG" for one size of a pack (docs/SPRINT-53.md).</summary>
    public string Label => Words.Label;

    /// <summary>One size of a pack: made when a product needs it, so not offered as a unit to choose.</summary>
    public bool IsSize => PackSizes.Read(Code, Name) is not null;

    internal UnitWords Words => new(Id, Code, Name, IsActive);

    internal static async Task<IReadOnlyList<PortalUnit>> ListAsync(IPortalCatalogStore store, Guid tenantId, CancellationToken ct)
    {
        var result = new List<PortalUnit>();
        foreach (var r in await store.MasterAsync(tenantId, "unit", ct))
        {
            using var doc = JsonDocument.Parse(r.PayloadJson);
            var p = doc.RootElement;
            var code = p.TryGetProperty("code", out var c) ? c.GetString() : null;
            if (code is null)
            {
                continue;
            }

            result.Add(new PortalUnit(r.Id, code, p.TryGetProperty("name", out var n) ? n.GetString() ?? code : code,
                p.TryGetProperty("decimalPlaces", out var d) && d.TryGetInt32(out var places) ? places : 0,
                !p.TryGetProperty("isActive", out var a) || a.ValueKind != JsonValueKind.False));
        }

        return result.OrderBy(u => u.Code == "PC" ? 0 : 1).ThenBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

public sealed record PortalTaxChoice(Guid Id, string Code, string Name);

public sealed record PortalAreaChoice(BusinessArea Area, string Name);

public sealed record PortalProductForm(string Sku, IReadOnlyList<PortalUnit> Units, IReadOnlyList<PortalTaxChoice> Taxes, IReadOnlyList<PortalNamed> Categories,
    IReadOnlyList<PortalNamed> Brands, IReadOnlyList<PortalAreaChoice> Areas, IReadOnlyList<PortalStore> Stores);

/// <param name="UnitId">The chosen unit. A second size of it gets a unit of its own (<see cref="PackSizes"/>).</param>
/// <param name="Quantity">Base units in one pack.</param>
/// <param name="Barcode">One, or several with a comma between them.</param>
public sealed record PortalNewPack(Guid UnitId, decimal Quantity, decimal? Price, string? Barcode);

/// <param name="Id">Made with the form: sending the same form twice adds one product.</param>
/// <param name="NewCategory">Typed name; wins over <paramref name="CategoryId"/> and is made when it doesn't exist.</param>
/// <param name="NewBrand">As <paramref name="NewCategory"/>.</param>
/// <param name="Service">The service it is added in: its opening stock goes there (docs/SPRINT-39.md).</param>
/// <param name="SoldAt">The branches that sell it (docs/SPRINT-44.md); null = all of them, also those added later.</param>
/// <param name="StorePrices">Base-unit price of a store that differs from the all-stores price.</param>
public sealed record PortalProductNew(Guid Id, string Sku, string Name, string? ReceiptName, ProductType Type, Guid BaseUnitId, Guid TaxCategoryId, Guid? CategoryId,
    string? NewCategory, BusinessArea? Areas, bool AllowPriceOverride, string? Barcode, decimal? Price, IReadOnlyDictionary<Guid, decimal> StorePrices,
    IReadOnlyList<PortalNewPack> Packs, IReadOnlyList<PortalOpening> Openings, Guid? BrandId = null, string? NewBrand = null,
    IReadOnlyList<PortalBreak>? QuantityPrices = null, PortalGadget? Gadget = null, BusinessArea? Service = null,
    IReadOnlyCollection<Guid>? SoldAt = null);

/// <summary>Serial numbers and warranty (docs/SPRINT-38.md). No days, no months and nobody chosen: the category's terms apply; 0 days and 0 months: no warranty.</summary>
public sealed record PortalGadget(SerialTracking Serials, string? Specs, int? ReplaceDays, int? Months, WarrantyBy? By)
{
    internal WarrantyTerms? Warranty => WarrantyTerms.From(ReplaceDays, Months, By);
}

/// <summary>What only the full edit page sends; null on <see cref="PortalProductSave"/> leaves all of it as it is.</summary>
/// <param name="Packs">All packs besides the base unit; those the form adds can be in <paramref name="NewPacks"/>.</param>
/// <param name="Barcodes">All barcodes.</param>
/// <param name="Gadget">null leaves it as it is.</param>
public sealed record PortalProductDetails(string Sku, Guid TaxCategoryId, bool AllowPriceOverride, IReadOnlyList<PortalPack> Packs, IReadOnlyList<PortalBarcode> Barcodes,
    Guid? BrandId, PortalGadget? Gadget = null, IReadOnlyList<PortalNewPack>? NewPacks = null);

public sealed record PortalPack(Guid UnitId, decimal Quantity);

public sealed record PortalBarcode(string Code, Guid UnitId);

/// <summary>Adds products on the portal (docs/SPRINT-23.md), with the rules of the devices: the record is made by the same domain class.</summary>
public sealed class PortalNewProductHandler(IPortalCatalogStore store, IPortalQueries queries, IPortalAuditLog audit, IClock clock, IAccountStore accounts,
    PortalStockHandler stock)
{
    public async Task<PortalProductForm> FormAsync(PortalActor actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var account = await accounts.ForTenantAsync(actor.TenantId, ct);
        var areas = PortalBusinesses.Active(f => account?.Bought(f, clock.UtcNow) ?? true);
        var highest = (await store.MasterAsync(actor.TenantId, "product", ct)).Concat(await store.DeletedAsync(actor.TenantId, "product", ct)).Select(r => Sku(r.PayloadJson))
            .Select(s => s is not null && s.All(char.IsAsciiDigit) && long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < 1_000_000_000 ? n : 0)
            .DefaultIfEmpty(0).Max();
        return new PortalProductForm((highest + 1).ToString(new string('0', ProductManagementHandler.SkuDigits), CultureInfo.InvariantCulture),
            (await PortalUnit.ListAsync(store, actor.TenantId, ct)).Where(u => u is { IsActive: true, IsSize: false }).ToList(), Taxes(actor.TenantId),
            await PortalGroupsHandler.CategoriesAsync(store, actor.TenantId, ct), await PortalGroupsHandler.BrandsAsync(store, actor.TenantId, ct),
            BusinessAreas.Each(areas).Select(a => new PortalAreaChoice(a, BusinessAreas.Title(a))).ToList(),
            await queries.StoresAsync(actor.TenantId, ct));
    }

    /// <summary>The three every business starts with; the devices make them with the same ids.</summary>
    internal static IReadOnlyList<PortalTaxChoice> Taxes(Guid tenantId) =>
        DefaultTaxCategories.All.Select(t => new PortalTaxChoice(SeedIds.For(tenantId, "tax:" + t.Code), t.Code, t.Name)).ToList();

    public async Task CreateAsync(PortalActor actor, PortalProductNew input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        if (input.Id == Guid.Empty)
        {
            throw new PortalCatalogException("Open the page again and retry.");
        }

        if (await store.ProductAsync(actor.TenantId, input.Id, ct) is null)
        {
            await AddAsync(actor, input, ct);
        }

        // Also when the product was already there: the first try may have stopped before the stock.
        await stock.OpenAsync(actor, input.Id, input.Service, input.Openings, ct);
    }

    private async Task AddAsync(PortalActor actor, PortalProductNew input, CancellationToken ct)
    {
        var form = await FormAsync(actor, ct);
        var baseUnit = form.Units.FirstOrDefault(u => u.Id == input.BaseUnitId) ?? throw new PortalCatalogException("Choose the unit it is counted in.");
        if (form.Taxes.All(t => t.Id != input.TaxCategoryId))
        {
            throw new PortalCatalogException("Choose VATable, VAT-exempt or zero-rated.");
        }

        var price = Price(input.Price, "the price for all branches");
        var now = clock.UtcNow;
        var writes = new List<PortalMasterWrite>();
        var category = PortalGroupsHandler.ChosenOrNew(actor.TenantId, PortalGroupKind.Category, input.CategoryId, input.NewCategory, form.Categories, now, writes, input.Service);
        var brand = PortalGroupsHandler.ChosenOrNew(actor.TenantId, PortalGroupKind.Brand, input.BrandId, input.NewBrand, form.Brands, now, writes);
        var units = await PortalUnit.ListAsync(store, actor.TenantId, ct);
        var chosen = input.Packs.Select(p => p.UnitId).ToList();
        var packs = WithUnits(actor.TenantId, baseUnit, [], input.Packs, units, now, writes);
        var product = Rule(() =>
        {
            var p = new Product(input.Id, actor.TenantId, input.Sku, input.Name, input.ReceiptName, input.Type, baseUnit.Id, input.TaxCategoryId, category, brand,
                input.AllowPriceOverride, now);
            if (input.Gadget is { } gadget)
            {
                p.SetGadgetDetails(gadget.Serials, gadget.Specs, gadget.Warranty, now); // before the areas: it moves the usual one
            }

            if (input.SoldAt is not null)
            {
                p.SetSoldAt(SoldAt(input.SoldAt, form.Stores), now);
            }

            if (input.Areas is { } areas && form.Areas.Count > 1)
            {
                p.SetAreas(areas, now);
            }

            if (!string.IsNullOrWhiteSpace(input.Barcode))
            {
                p.AddBarcode(input.Barcode, baseUnit.Id, now);
            }

            foreach (var (pack, typed) in packs.Zip(input.Packs))
            {
                PortalCatalogException.For(typed, () =>
                {
                    p.AddPackSize(pack.UnitId, new Quantity(pack.Quantity), now);
                    return Codes(pack.Barcode).Select(code => p.AddBarcode(code, pack.UnitId, now)).ToList();
                });
            }

            return p;
        });
        await EnsureFreeAsync(store, actor.TenantId, product.Id, product.Sku, product.Barcodes.Select(b => b.Code), ct);
        if (input.Openings.Count > 0 && product.Type != ProductType.Stock)
        {
            throw new PortalCatalogException("Only stock items have an opening stock.");
        }

        if (input.Openings.Select(o => o.StoreId).Concat(input.StorePrices.Keys).Where(s => !product.IsSoldAt(s)).Select(s => form.Stores.FirstOrDefault(x => x.Id == s)?.Name)
            .FirstOrDefault(n => n is not null) is { } not)
        {
            throw new PortalCatalogException($"You typed a price or opening stock for {not}, which doesn't sell this product. Tick {not}, or empty those boxes.");
        }

        foreach (var o in input.Openings)
        {
            PortalStockHandler.CheckOpening(product.Name, o, baseUnit.DecimalPlaces);
        }

        writes.Add(new PortalMasterWrite("product", product.Id, null, 0, product.RowVersion, Json(CatalogPayloads.Product(product))));
        var prices = new PortalPriceWrites(actor.TenantId, product.Id, (await store.PriceListsAsync(actor.TenantId, ct)).Select(l => l.Id), now);
        var all = PortalPriceLists.AllStores(actor.TenantId);
        prices.Add(writes, all, baseUnit.Id, price);
        foreach (var pack in packs)
        {
            prices.Add(writes, all, pack.UnitId, Price(pack.Price, "a price for each pack"));
        }

        foreach (var (storeId, amount) in input.StorePrices)
        {
            var at = form.Stores.FirstOrDefault(s => s.Id == storeId) ?? throw new PortalNotFoundException("That branch is not in your business.");
            prices.Add(writes, PortalPriceLists.Of(actor.TenantId, at), baseUnit.Id, Price(amount, "a price for " + at.Name));
        }

        foreach (var lines in (input.QuantityPrices ?? []).GroupBy(l => l.UnitId))
        {
            var unit = product.HasUnit(lines.Key) ? form.Units.First(u => u.Id == lines.Key)
                : chosen.Contains(lines.Key) ? throw PortalCatalogException.At(lines.First(),
                    $"This product has more than one size of {form.Units.First(u => u.Id == lines.Key).Code}. Add it without that quantity price, then set the price in the product for the size you mean.")
                : throw PortalCatalogException.At(lines.First(), "A quantity price is for a unit this product is not sold by. Add that pack too, or choose another unit.");
            prices.AddBreaks(writes, unit.Id, PriceBreaks.Changes([], PortalQuantityPrices.Check(lines, unit,
                unit.Id == baseUnit.Id ? price : packs.First(p => p.UnitId == unit.Id).Price)));
        }

        if (!await store.SaveAsync(actor.TenantId, actor.UserId, writes, now, ct))
        {
            throw new PortalCatalogException("This was changed at the same moment somewhere else. Try again.");
        }

        await audit.WriteAsync(actor.TenantId, actor.UserId, "product.added",
            string.Create(CultureInfo.InvariantCulture, $"{product.Sku} {product.Name}, {price:0.00} per {baseUnit.Code}"), ct);
    }

    /// <summary>
    /// Gives each new pack its unit: the chosen one, or a size of it when the product has (or gets) more than one size (docs/SPRINT-53.md). Units to make go
    /// into <paramref name="writes"/>, before the product that uses them.
    /// </summary>
    internal static IReadOnlyList<PortalNewPack> WithUnits(Guid tenantId, PortalUnit baseUnit, IEnumerable<PortalPack> has, IReadOnlyList<PortalNewPack> added,
        IReadOnlyList<PortalUnit> units, DateTimeOffset now, List<PortalMasterWrite> writes)
    {
        var packs = has.Select(p => (p.UnitId, Holds: p.Quantity)).ToList();
        var all = units.Select(u => u.Words).ToList();
        var result = new List<PortalNewPack>();
        foreach (var pack in added)
        {
            var chosen = all.FirstOrDefault(u => u.Id == pack.UnitId) ?? throw PortalCatalogException.At(pack, "Choose a unit for each pack.");
            CheckPack(pack, pack.Quantity, chosen.Code, baseUnit.Code);
            var unit = PortalCatalogException.For(pack, () => PackSizes.For(chosen, baseUnit.Words, pack.Quantity, packs, all, code => SeedIds.Unit(tenantId, code), added.Count(p => p.UnitId == pack.UnitId) > 1));
            if (unit.IsNew)
            {
                var made = Rule(() => new UnitOfMeasure(unit.Id, tenantId, unit.Code, unit.Name, 0, now));
                writes.Add(new PortalMasterWrite("unit", made.Id, null, 0, made.RowVersion, Json(CatalogPayloads.Unit(made))));
                all.Add(made.Words);
            }

            _ = PortalCatalogException.For(pack, () => Price(pack.Price, $"the price of one {(unit.Id == chosen.Id ? chosen.Code : unit.Name)}"));
            packs.Add((unit.Id, pack.Quantity));
            result.Add(pack with { UnitId = unit.Id });
        }

        return result;
    }

    internal static string[] Codes(string? typed) => (typed ?? string.Empty).Split([',', ';', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The ticked branches, checked. All of a business with one branch is that branch and those added later.</summary>
    internal static IReadOnlyCollection<Guid> SoldAt(IReadOnlyCollection<Guid> ticked, IReadOnlyList<PortalStore> stores)
    {
        if (stores.Count < 2)
        {
            return [];
        }

        if (ticked.Any(t => stores.All(s => s.Id != t)))
        {
            throw new PortalCatalogException("That branch is not in your business.");
        }

        return ticked.Count > 0 ? ticked : throw new PortalCatalogException("Tick at least one branch that sells this product.");
    }

    /// <summary>A device refuses a product whose SKU or barcode it already has on another one, so the portal must not make it.</summary>
    internal static async Task EnsureFreeAsync(IPortalCatalogStore store, Guid tenantId, Guid productId, string sku, IEnumerable<string> barcodes, CancellationToken ct)
    {
        var codes = barcodes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if ((await store.DeletedAsync(tenantId, "product", ct)).Any(r => string.Equals(Sku(r.PayloadJson), sku, StringComparison.OrdinalIgnoreCase)))
        {
            throw new PortalCatalogException($"SKU {sku} belongs to a product you deleted; its old sales still carry it. Type another SKU.");
        }

        foreach (var r in await store.MasterAsync(tenantId, "product", ct))
        {
            if (r.Id == productId)
            {
                continue;
            }

            using var doc = JsonDocument.Parse(r.PayloadJson);
            var p = doc.RootElement;
            var name = p.TryGetProperty("name", out var n) ? n.GetString() : "another product";
            if (p.TryGetProperty("sku", out var s) && string.Equals(s.GetString(), sku, StringComparison.OrdinalIgnoreCase))
            {
                throw new PortalCatalogException($"SKU {sku} is already used by {name}.");
            }

            if (codes.Count > 0 && p.TryGetProperty("barcodes", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var b in list.EnumerateArray())
                {
                    if (b.TryGetProperty("code", out var c) && c.GetString() is { } code && codes.Contains(code))
                    {
                        throw new PortalCatalogException($"Barcode {code} is already used by {name}.");
                    }
                }
            }
        }
    }

    internal static T Rule<T>(Func<T> make)
    {
        try
        {
            return make();
        }
        catch (DomainException ex)
        {
            throw new PortalCatalogException(ex.Message);
        }
    }

    /// <summary>Names the unit and points at the line.</summary>
    internal static void CheckPack(object line, decimal quantity, string unit, string baseUnit)
    {
        if (quantity <= 0)
        {
            throw PortalCatalogException.At(line, $"Type how many {baseUnit} one {unit} holds.");
        }
    }

    internal static decimal Price(decimal? amount, string what) => amount switch
    {
        null => throw new PortalCatalogException($"Type {what}."),
        < 0 or > 99_999_999m => throw new PortalCatalogException("Prices must be between 0 and 99,999,999."),
        _ => amount.Value,
    };

    private static string? Sku(string payload)
    {
        using var doc = JsonDocument.Parse(payload);
        return doc.RootElement.TryGetProperty("sku", out var s) ? s.GetString() : null;
    }

    internal static string Json(object payload) => JsonSerializer.Serialize(payload, JsonSerializerOptions.Web);
}

/// <param name="Service">The service it is for; null = the first prices.</param>
internal sealed record PortalPriceListInfo(Guid Id, string Code, string Name, Guid? StoreId, BusinessArea? Service = null);

/// <summary>The all-stores list and one list per store (made when first used, with the same ids the devices use).</summary>
internal static class PortalPriceLists
{
    public static PortalPriceListInfo AllStores(Guid tenantId) => new(SeedIds.For(tenantId, "price-list:default"), PriceList.DefaultCode, "All branches", null);

    public static PortalPriceListInfo Of(Guid tenantId, PortalStore s)
    {
        var name = $"{s.Name} prices";
        return new PortalPriceListInfo(SeedIds.For(tenantId, "price-list:branch:" + s.Id.ToString("N")), "S-" + s.Id.ToString("N")[..8].ToUpperInvariant(),
            name.Length <= 100 ? name : name[..100], s.Id);
    }

    /// <summary>A service's own prices, in all branches or in one; the same record a counter makes.</summary>
    public static PortalPriceListInfo OfService(Guid tenantId, BusinessArea service, PortalStore? s)
    {
        var list = ServicePriceLists.New(tenantId, service, s?.Id, DateTimeOffset.UnixEpoch, null);
        return new PortalPriceListInfo(list.Id, list.Code, s is null ? "All branches" : Of(tenantId, s).Name, s?.Id, service);
    }
}

/// <summary>New price records of one product, and the price lists they need. Prices are never changed: each is a new one from now on.</summary>
internal sealed class PortalPriceWrites(Guid tenantId, Guid productId, IEnumerable<Guid> existingLists, DateTimeOffset now)
{
    private readonly HashSet<Guid> _lists = existingLists.ToHashSet();

    /// <param name="amount">null: the store goes back to the all-stores price.</param>
    public void Add(List<PortalMasterWrite> writes, PortalPriceListInfo list, Guid unitId, decimal? amount)
    {
        EnsureList(writes, list);
        var id = Guid.CreateVersion7();
        writes.Add(new PortalMasterWrite(list.Service is null ? "price" : MasterDataApplier.ServicePrice, id, productId, 0, 1, JsonSerializer.Serialize(new
        {
            id, tenantId, priceListId = list.Id, productId, unitId, area = list.Service?.ToString(), amount, usesDefault = amount is null, effectiveFrom = now, createdAt = now, createdBy = (Guid?)null,
        })));
    }

    /// <summary>One change of a unit's quantity prices, as a device sends it (catalog.price_breaks.set).</summary>
    public void AddBreaks(List<PortalMasterWrite> writes, Guid unitId, IReadOnlyList<BreakChange> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        var list = PortalPriceLists.AllStores(tenantId);
        EnsureList(writes, list);
        writes.Add(new PortalMasterWrite("price_breaks", Guid.CreateVersion7(), productId, 0, 1, JsonSerializer.Serialize(new
        {
            productId, tenantId, priceListId = list.Id, unitId,
            rows = rows.Select(r => new
            {
                id = Guid.CreateVersion7(), minQuantity = r.MinQuantity.Value, price = r.Price?.Amount, bundleTotal = r.BundleTotal?.Amount, effectiveFrom = now, createdAt = now, createdBy = (Guid?)null,
            }),
        })));
    }

    private void EnsureList(List<PortalMasterWrite> writes, PortalPriceListInfo list)
    {
        if (_lists.Add(list.Id))
        {
            writes.Add(new PortalMasterWrite(list.Service is null ? "price_list" : MasterDataApplier.ServicePriceList, list.Id, null, 0, 1, JsonSerializer.Serialize(new
            {
                id = list.Id, tenantId, code = list.Code, name = list.Service is { } s ? BusinessAreas.Title(s) + " prices" : list.Name, branchId = list.StoreId,
                area = list.Service?.ToString(),
            })));
        }
    }
}
