using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Domain.Licensing;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Portal;

public sealed record PortalProductsView(IReadOnlyList<PortalProductRow> Rows, int Total, int Page, int PageSize, PortalFilterChoices Filter);

/// <summary>One price box on the edit page: a unit in one price list (all stores, or one store).</summary>
public sealed record PortalPriceCell(Guid PriceListId, string ListName, Guid? StoreId, Guid UnitId, string Unit, decimal? Amount);

public sealed record PortalProductEdit(
    Guid Id,
    long RowVersion,
    string Sku,
    string Name,
    string? ReceiptName,
    Guid? CategoryId,
    bool IsActive,
    string Type,
    Guid? BaseUnitId,
    IReadOnlyList<PortalNamed> Categories,
    IReadOnlyList<PortalPriceCell> Prices,
    PortalProductDetails? Details,
    IReadOnlyList<PortalTaxChoice> Taxes,
    IReadOnlyList<PortalUnit> Units,
    IReadOnlyList<PortalNamed> Brands,
    IReadOnlyList<PortalBreak> QuantityPrices,
    IReadOnlyList<string> QuantityNotes)
{
    /// <summary>How each unit of the product reads ("SACK 25 KG").</summary>
    public IReadOnlyDictionary<Guid, string> UnitLabels { get; init; } = new Dictionary<Guid, string>();

    /// <summary>Serial numbers, specs and warranty are on the page: it is a Computers and gadgets item, already has such details, or can be ticked as one.</summary>
    public bool ShowGadget { get; init; }

    /// <summary>They show only while Computers and gadgets is ticked in "Used in".</summary>
    public bool GadgetWhenTicked { get; init; }

    /// <summary>The service it is open in (docs/SPRINT-39.md): <see cref="Prices"/> are that service's. Null when none was chosen.</summary>
    public BusinessArea? Service { get; init; }

    /// <summary>What the business sells, to tick where it is used; empty with one service.</summary>
    public IReadOnlyList<PortalAreaChoice> Services { get; init; } = [];

    /// <summary>The services that use it.</summary>
    public BusinessArea Areas { get; init; }

    public IReadOnlyList<PortalStore> Stores { get; init; } = [];

    /// <summary>The branches that sell it (docs/SPRINT-44.md); empty = all of them.</summary>
    public IReadOnlyList<Guid> SoldAt { get; init; } = [];

    /// <summary>The prices shown are the service's own to set; other services keep theirs.</summary>
    public bool OwnPrices { get; init; }

    /// <summary>The service has no price of its own yet and uses the first one.</summary>
    public bool UsesFirstPrice { get; init; }

    /// <summary>The service that keeps the quantity prices, when it is another one than <see cref="Service"/>.</summary>
    public BusinessArea? QuantityPricesIn { get; init; }
}

/// <summary>What the owner typed. Price keys are "listId:unitId"; an empty price for a store means "use the all-stores price".</summary>
/// <param name="Service">The service the product was open in.</param>
/// <param name="Areas">The ticked services; null leaves them as they are.</param>
/// <param name="SoldAt">The ticked branches; null leaves them as they are.</param>
/// <param name="AllBranches">Every branch sells it, also those added later; wins over <paramref name="SoldAt"/>.</param>
public sealed record PortalProductSave(Guid Id, long RowVersion, string Name, string? ReceiptName, Guid? CategoryId, bool IsActive,
    IReadOnlyDictionary<string, decimal?> Prices, PortalProductDetails? Details = null, string? NewCategory = null, string? NewBrand = null,
    PortalBreaksSave? QuantityPrices = null, BusinessArea? Service = null, BusinessArea? Areas = null,
    IReadOnlyCollection<Guid>? SoldAt = null, bool AllBranches = false);

public class PortalCatalogException(string message) : Exception(message)
{
    /// <summary>The line of the form that it is about (a <see cref="PortalNewPack"/>, a <see cref="PortalPack"/> or a <see cref="PortalBreak"/>), so the page can mark it.</summary>
    public object? Line { get; private set; }

    /// <summary>Anything refused inside is about this line.</summary>
    public static T For<T>(object line, Func<T> make)
    {
        ArgumentNullException.ThrowIfNull(make);
        try
        {
            return make();
        }
        catch (PortalCatalogException ex)
        {
            ex.Line ??= line;
            throw;
        }
        catch (DomainException ex)
        {
            throw new PortalCatalogException(ex.Message) { Line = line };
        }
    }

    internal static PortalCatalogException At(object line, string message) => new(message) { Line = line };
}

/// <summary>What the account's plan leaves out on the portal (docs/SPRINT-11.md §4).</summary>
public static class PortalPlan
{
    /// <summary>A business without an account row is not limited, like a device without a licence.</summary>
    public static bool HasCentral(AccountInfo? account) => account?.Includes(PlanFeatures.Central, DateTimeOffset.UtcNow) ?? true;

    internal static async Task EnsureCentralAsync(IAccountStore accounts, PortalActor actor, CancellationToken cancellationToken)
    {
        var account = await accounts.ForTenantAsync(actor.TenantId, cancellationToken);
        if (!HasCentral(account))
        {
            throw new PortalCatalogException(account!.IsStopped(PlanFeatures.Central)
                ? "Changing records on the portal is paused by your provider for now. Change them on your counter."
                : $"Changing records on the portal is not in the {account!.Plan.Name} plan. Change them on your counter.");
        }
    }
}

/// <summary>
/// Portal side of central management (Sprint 10 Step 3): the owner edits a product's details and prices for all stores or
/// one store. The change becomes a new version in the server's master store; devices take it on their next download
/// (server wins). Prices are never overwritten: each change is a new price from now on, like on the device.
/// </summary>
public sealed class PortalCatalogHandler(IPortalCatalogStore store, IPortalQueries queries, IPortalAuditLog audit, IClock clock, IAccountStore accounts,
    PortalItemFilters filters, IPortalStockStore stock)
{
    public const int PageSize = 50;

    public async Task<PortalProductsView> ListAsync(PortalActor actor, PortalItemFilter filter, int page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        page = Math.Max(1, page);
        var (choices, query) = await filters.ResolveAsync(actor, filter, cancellationToken);
        var (rows, total) = await store.ProductsAsync(actor.TenantId, query, (page - 1) * PageSize, PageSize, cancellationToken);
        var places = await filters.PlacesAsync(actor, cancellationToken);
        var names = places.Branches.Count == 0 ? [] : (await queries.StoresAsync(actor.TenantId, cancellationToken)).ToDictionary(s => s.Id, s => s.Name);
        rows = rows.Select(r => r with
        {
            Areas = places.AreasOf(r.Id) & places.Active,
            OnlyIn = places.Branches.GetValueOrDefault(r.Id)?.Where(names.ContainsKey).Select(s => names[s]).Order(StringComparer.CurrentCultureIgnoreCase).ToList() ?? [],
        }).ToList();
        if (query.Service is { } service)
        {
            // Quantity prices belong to the product's first service; the others have them only while they use the first price.
            rows = rows.Select(r => r.OwnPrice && places.Of(r.Id, null) != places.Of(r.Id, service) ? r with { QuantityPrices = [] } : r).ToList();
        }

        return new PortalProductsView(rows, total, page, PageSize, choices);
    }

    public async Task<PortalProductEdit> GetAsync(PortalActor actor, Guid productId, BusinessArea? service, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var found = await store.ProductAsync(actor.TenantId, productId, cancellationToken) ?? throw new PortalNotFoundException("This product is not in your business.");
        var p = JsonNode.Parse(found.PayloadJson)!.AsObject();
        var units = await store.UnitsAsync(actor.TenantId, cancellationToken);
        var prices = await store.PricesAsync(actor.TenantId, productId, cancellationToken);
        var now = clock.UtcNow;
        var places = await filters.PlacesAsync(actor, cancellationToken);
        var sheet = await SheetAsync(actor.TenantId, productId, service, places, prices, now, cancellationToken);
        var labels = Labels(p, units);
        var cells = UnitIds(p).SelectMany(unit => sheet.Lists.Select(list =>
            new PortalPriceCell(list.Id, list.Name, list.StoreId, unit, labels[unit], sheet.Amount(list, unit)))).ToList();

        var breakRows = await store.PriceBreaksAsync(actor.TenantId, productId, cancellationToken);
        var allStores = PortalPriceLists.AllStores(actor.TenantId).Id;
        var breaks = UnitIds(p).SelectMany(u => PortalQuantityPrices.InForce(breakRows, allStores, u, now).Select(b => PortalBreak.Of(u, b)))
            .ToList();
        var first = places.Of(productId, null);

        var details = Details(found.PayloadJson);
        var (areas, services) = (places.AreasOf(productId), PortalItemFilters.Services(places.Active));
        var hasGadget = details?.Gadget is { } g && g != new PortalGadget(SerialTracking.None, null, null, null, null);
        var gadgetTick = services.Any(s => s.Area == BusinessArea.Gadgets);
        var showGadget = hasGadget || (details is not null && (gadgetTick || areas.HasFlag(BusinessArea.Gadgets))
            && ((await accounts.ForTenantAsync(actor.TenantId, cancellationToken))?.Bought(PlanFeatures.Gadgets, now) ?? true));
        return new PortalProductEdit(productId, found.RowVersion, Str(p, "sku") ?? string.Empty, Str(p, "name") ?? string.Empty, Str(p, "receiptName"),
            Id(p, "categoryId"), p["isActive"]?.GetValue<bool>() ?? true, Str(p, "type") ?? string.Empty, Id(p, "baseUnitId"),
            await PortalGroupsHandler.CategoriesAsync(store, actor.TenantId, cancellationToken), cells, details, PortalNewProductHandler.Taxes(actor.TenantId),
            (await PortalUnit.ListAsync(store, actor.TenantId, cancellationToken)).Where(u => u.IsActive || UnitIds(p).Contains(u.Id)).ToList(),
            await PortalGroupsHandler.BrandsAsync(store, actor.TenantId, cancellationToken), breaks, PortalQuantityPrices.Notes(cells, breaks))
        {
            UnitLabels = labels,
            ShowGadget = showGadget, GadgetWhenTicked = showGadget && !hasGadget && gadgetTick,
            Service = places.Checked(service) is null ? null : places.Of(productId, service),
            Stores = await queries.StoresAsync(actor.TenantId, cancellationToken), SoldAt = places.Branches.GetValueOrDefault(productId) ?? [],
            Services = services, Areas = areas, OwnPrices = sheet.Service is not null,
            UsesFirstPrice = sheet.Service is not null && UnitIds(p).All(u => !sheet.HasOwn(u)),
            QuantityPricesIn = sheet.Service is { } own && own != first ? first : null,
        };
    }

    public async Task SaveAsync(PortalActor actor, PortalProductSave input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        await PortalPlan.EnsureCentralAsync(accounts, actor, cancellationToken);
        var found = await store.ProductAsync(actor.TenantId, input.Id, cancellationToken) ?? throw new PortalNotFoundException("This product is not in your business.");
        if (found.RowVersion != input.RowVersion)
        {
            throw new PortalCatalogException("This product was changed on a counter while you were editing. Open it again and redo your change.");
        }

        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > Product.NameMaxLength)
        {
            throw new PortalCatalogException($"Type a name of up to {Product.NameMaxLength} characters.");
        }

        var receipt = string.IsNullOrWhiteSpace(input.ReceiptName) ? null : input.ReceiptName.Trim();
        if (receipt is { Length: > Product.ReceiptNameMaxLength })
        {
            throw new PortalCatalogException($"The receipt name can have at most {Product.ReceiptNameMaxLength} characters.");
        }

        if (input.CategoryId is { } cat && (await store.CategoriesAsync(actor.TenantId, cancellationToken)).All(c => c.Id != cat))
        {
            throw new PortalCatalogException("Choose one of your categories.");
        }

        var now = clock.UtcNow;
        var places = await filters.PlacesAsync(actor, cancellationToken);
        var writes = new List<PortalMasterWrite>();
        if (input.NewCategory is not null)
        {
            input = input with
            {
                CategoryId = PortalGroupsHandler.ChosenOrNew(actor.TenantId, PortalGroupKind.Category, input.CategoryId, input.NewCategory,
                    await store.CategoriesAsync(actor.TenantId, cancellationToken), now, writes, places.Checked(input.Service)),
            };
        }

        if (input.Details is { } typed)
        {
            input = input with
            {
                Details = typed with
                {
                    BrandId = PortalGroupsHandler.ChosenOrNew(actor.TenantId, PortalGroupKind.Brand, typed.BrandId, input.NewBrand,
                        await PortalGroupsHandler.BrandsAsync(store, actor.TenantId, cancellationToken), now, writes),
                },
            };
        }

        var p = JsonNode.Parse(found.PayloadJson)!.AsObject();
        var before = p.ToJsonString();
        IReadOnlyList<PortalNewPack> added = [];
        if (input.Details is { NewPacks: { Count: > 0 } wanted } withPacks)
        {
            var allUnits = await PortalUnit.ListAsync(store, actor.TenantId, cancellationToken);
            var counted = allUnits.FirstOrDefault(u => u.Id == Id(p, "baseUnitId")) ?? throw new PortalCatalogException("This product's record is incomplete. Save it once on a counter.");
            added = PortalNewProductHandler.WithUnits(actor.TenantId, counted, withPacks.Packs, wanted, allUnits, now, writes);
            input = input with
            {
                Details = withPacks with
                {
                    Packs = [.. withPacks.Packs, .. added.Select(a => new PortalPack(a.UnitId, a.Quantity))],
                    Barcodes = [.. withPacks.Barcodes, .. added.SelectMany(a => PortalNewProductHandler.Codes(a.Barcode).Select(c => new PortalBarcode(c, a.UnitId)))],
                },
            };
        }

        if (input.Details is { } details)
        {
            await SetDetailsAsync(actor.TenantId, input.Id, p, details, name, receipt, input.CategoryId, input.IsActive, now, cancellationToken);
        }

        var used = await SetAreasAsync(actor, input, p, places, name, cancellationToken);
        var soldAt = await SetSoldAtAsync(actor, input, p, places, name, cancellationToken);
        var units = UnitIds(p).ToHashSet();
        var prices = await store.PricesAsync(actor.TenantId, input.Id, cancellationToken);
        var newPrices = new PortalPriceWrites(actor.TenantId, input.Id, (await store.PriceListsAsync(actor.TenantId, cancellationToken)).Select(l => l.Id), now);
        var sheet = await SheetAsync(actor.TenantId, input.Id, input.Service, places, prices, now, cancellationToken);
        var lists = sheet.Lists;
        input = input with
        {
            Prices = input.Prices.Concat(added.Select(a => KeyValuePair.Create($"{lists[0].Id}:{a.UnitId}", (decimal?)PortalNewProductHandler.Price(a.Price, "a price for the new pack"))))
                .GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Last().Value),
        };
        var changes = new List<string>();
        if (used is not null)
        {
            changes.Add(used);
        }

        if (soldAt is not null)
        {
            changes.Add(soldAt);
        }

        var oldName = Str(p, "name");
        var detailsChanged = before != p.ToJsonString() || oldName != name || Str(p, "receiptName") != (receipt ?? Default(name)) || Id(p, "categoryId") != input.CategoryId
                             || (p["isActive"]?.GetValue<bool>() ?? true) != input.IsActive;
        if (detailsChanged)
        {
            var version = found.RowVersion + 1;
            p["name"] = name;
            p["receiptName"] = receipt ?? Default(name);
            p["categoryId"] = input.CategoryId?.ToString();
            p["isActive"] = input.IsActive;
            p["rowVersion"] = version;
            p["updatedAt"] = now.ToString("O", CultureInfo.InvariantCulture);
            writes.Add(new PortalMasterWrite("product", input.Id, null, found.RowVersion, version, p.ToJsonString()));
            changes.Add(oldName == name ? "details" : $"name '{oldName}' to '{name}'");
        }

        var pricesBefore = UnitIds(p).Distinct().ToDictionary(u => u, sheet.Shown); // the quantity prices are checked when a normal price changes
        foreach (var (key, amount) in Ordered(input.Prices, lists[0].Id))
        {
            var parts = key.Split(':');
            if (parts.Length != 2 || !Guid.TryParse(parts[0], out var listId) || !Guid.TryParse(parts[1], out var unitId)
                || !units.Contains(unitId) || lists.FirstOrDefault(l => l.Id == listId) is not { } list)
            {
                continue;
            }

            if (amount is < 0 or > 99_999_999m)
            {
                throw new PortalCatalogException("Prices must be between 0 and 99,999,999.");
            }

            if (list.StoreId is null && amount is null)
            {
                continue; // the all-stores price can't be removed, only changed
            }

            if (sheet.Amount(list, unitId) == amount)
            {
                continue;
            }

            var (target, value) = sheet.Set(list, unitId, amount);
            newPrices.Add(writes, target, unitId, value);
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"{(target.Service is { } s ? BusinessAreas.Title(s) + ", " : string.Empty)}{list.Name} price {(amount is null ? "uses all-stores" : amount.Value.ToString("0.00", CultureInfo.InvariantCulture))}"));
        }

        if (input.QuantityPrices is { } typedBreaks)
        {
            await SetQuantityPricesAsync(actor.TenantId, input, typedBreaks, UnitIds(p).ToList(), sheet, pricesBefore, newPrices, writes, changes, now, cancellationToken);
        }

        if (writes.Count == 0)
        {
            return;
        }

        if (!await store.SaveAsync(actor.TenantId, actor.UserId, writes, now, cancellationToken))
        {
            throw new PortalCatalogException("This product was changed on a counter while you were editing. Open it again and redo your change.");
        }

        await audit.WriteAsync(actor.TenantId, actor.UserId, "product.edited",
            $"{Str(p, "sku")} {name}: {string.Join("; ", changes)}", cancellationToken);
    }

    /// <summary>A product used by one service has one set of prices, as before; used by several, each service has its own (docs/SPRINT-39.md).</summary>
    private async Task<PriceSheet> SheetAsync(Guid tenantId, Guid productId, BusinessArea? service, PortalPlaces places, IReadOnlyList<PortalPrice> prices,
        DateTimeOffset now, CancellationToken ct)
    {
        var stores = await queries.StoresAsync(tenantId, ct);
        var ofServices = (await store.PriceListsAsync(tenantId, ct)).Where(l => l.Service is not null).Select(l => l.Id).ToHashSet();
        var used = places.AreasOf(productId) & places.Active;
        var several = (used != 0 && !ServiceRules.IsOne(used)) || prices.Any(x => ofServices.Contains(x.PriceListId));
        return new PriceSheet(tenantId, stores, several && places.Checked(service) is not null ? places.Of(productId, service) : null, prices, now);
    }

    /// <summary>All branches first: what a branch then needs of its own depends on it.</summary>
    private static IEnumerable<KeyValuePair<string, decimal?>> Ordered(IReadOnlyDictionary<string, decimal?> typed, Guid allBranches) =>
        typed.OrderBy(x => x.Key.StartsWith(allBranches.ToString(), StringComparison.OrdinalIgnoreCase) ? 0 : 1);

    /// <summary>The prices the edit page shows and what a change of one of them writes, with the counters' order: the service's price in the branch, the
    /// service's price, the branch's price, the first price.</summary>
    private sealed class PriceSheet(Guid tenantId, IReadOnlyList<PortalStore> stores, BusinessArea? service, IReadOnlyList<PortalPrice> prices, DateTimeOffset now)
    {
        private readonly Dictionary<(Guid List, Guid Unit), decimal?> _typed = [];

        /// <summary>Null: the product has one set of prices.</summary>
        public BusinessArea? Service { get; } = service;

        public IReadOnlyList<PortalPriceListInfo> Lists { get; } = service is { } s
            ? [PortalPriceLists.OfService(tenantId, s, null), .. stores.Select(b => PortalPriceLists.OfService(tenantId, s, b))]
            : [PortalPriceLists.AllStores(tenantId), .. stores.Select(b => PortalPriceLists.Of(tenantId, b))];

        public bool HasOwn(Guid unit) => Service is not null && Stored(Lists[0].Id, unit) is not null;

        /// <summary>What counts in all branches.</summary>
        public decimal? Shown(Guid unit) => Amount(Lists[0], unit);

        public decimal? Amount(PortalPriceListInfo list, Guid unit) => Stored(list.Id, unit)
            ?? (Service is null || (list.StoreId is not null && HasOwn(unit)) ? null : Stored(Plain(list).Id, unit));

        /// <summary>The list a changed price goes to and what is written there.</summary>
        public (PortalPriceListInfo List, decimal? Amount) Set(PortalPriceListInfo list, Guid unit, decimal? amount)
        {
            var target = Service is not null && Stored(Lists[0].Id, unit) is null && Stored(PortalPriceLists.AllStores(tenantId).Id, unit) is null
                ? Plain(list) // the first price of a unit is for every service until one sets its own
                : list;
            if (amount is null && target.Service is not null && !HasOwn(unit) && Stored(Plain(list).Id, unit) is not null)
            {
                amount = Shown(unit); // the branch's old price would come back
            }

            _typed[(target.Id, unit)] = amount;
            return (target, amount);
        }

        private PortalPriceListInfo Plain(PortalPriceListInfo list) =>
            list.StoreId is { } id ? PortalPriceLists.Of(tenantId, stores.First(s => s.Id == id)) : PortalPriceLists.AllStores(tenantId);

        private decimal? Stored(Guid list, Guid unit) => _typed.TryGetValue((list, unit), out var typed) ? typed : InForce(prices, list, unit, now)?.Amount;
    }

    /// <summary>The product's record with the services that use it.</summary>
    internal static PortalMasterWrite WithAreas(Guid id, (string PayloadJson, long RowVersion) found, BusinessArea areas, DateTimeOffset now)
    {
        var p = JsonNode.Parse(found.PayloadJson)!.AsObject();
        p["areas"] = areas.ToString();
        p["rowVersion"] = found.RowVersion + 1;
        p["updatedAt"] = now.ToString("O", CultureInfo.InvariantCulture);
        return new PortalMasterWrite("product", id, null, found.RowVersion, found.RowVersion + 1, p.ToJsonString());
    }

    /// <summary>Puts the ticked services into the record. One with stock keeps it, or the stock would be on no page.</summary>
    /// <returns>What changed, for the activity list.</returns>
    private async Task<string?> SetAreasAsync(PortalActor actor, PortalProductSave input, JsonObject p, PortalPlaces places, string name, CancellationToken ct)
    {
        var old = places.AreasOf(input.Id);
        if (input.Areas is not { } ticked || ServiceRules.IsOne(places.Active))
        {
            return null;
        }

        var kept = old & ~places.Active; // a service that is off is not on the page
        if ((ticked & places.Active) == 0)
        {
            throw new PortalCatalogException("Tick at least one service that uses this product.");
        }

        var areas = kept | (ticked & places.Active);
        if (areas == old)
        {
            return null;
        }

        if ((await stock.ServicesAsync(actor.TenantId, null, input.Id, ct)).FirstOrDefault(s => (s.Service & old & ~areas) != 0 && s.OnHand != 0) is { } left)
        {
            throw new PortalCatalogException(string.Create(CultureInfo.InvariantCulture,
                $"{BusinessAreas.Title(left.Service)} still has {left.OnHand:#,0.####} of {name}. Transfer it to another service or correct it to zero first, then untick it."));
        }

        p["areas"] = areas.ToString();
        return "used in " + string.Join(", ", BusinessAreas.Each(areas).Select(BusinessAreas.Title));
    }

    /// <summary>Puts the ticked branches into the record. One with stock keeps it, like a service.</summary>
    /// <returns>What changed, for the activity list.</returns>
    private async Task<string?> SetSoldAtAsync(PortalActor actor, PortalProductSave input, JsonObject p, PortalPlaces places, string name, CancellationToken ct)
    {
        if (input is { SoldAt: null, AllBranches: false })
        {
            return null;
        }

        var stores = await queries.StoresAsync(actor.TenantId, ct);
        var old = places.Branches.GetValueOrDefault(input.Id) ?? [];
        var now = input.AllBranches ? [] : PortalNewProductHandler.SoldAt(input.SoldAt!, stores);
        if (old.ToHashSet().SetEquals(now))
        {
            return null;
        }

        foreach (var s in stores.Where(s => now.Count > 0 && !now.Contains(s.Id)))
        {
            if ((await stock.ServicesAsync(actor.TenantId, s.Id, input.Id, ct)).FirstOrDefault(x => x.OnHand != 0) is { } left)
            {
                throw new PortalCatalogException(string.Create(CultureInfo.InvariantCulture,
                    $"{s.Name} still has {left.OnHand:#,0.####} of {name}. Transfer it to another branch or correct it to zero first, then untick it."));
            }
        }

        p["soldAt"] = new JsonArray([.. now.Select(id => (JsonNode)id.ToString())]);
        return "sold at " + (now.Count == 0 ? "all branches" : string.Join(", ", stores.Where(s => now.Contains(s.Id)).Select(s => s.Name)));
    }

    /// <summary>
    /// Adds what differs, unit by unit. A unit the owner left alone stays as it is now, also when a counter changed it meanwhile; one that both changed
    /// is refused, so nobody's price is lost unseen.
    /// </summary>
    private async Task SetQuantityPricesAsync(Guid tenantId, PortalProductSave input, PortalBreaksSave typed, List<Guid> unitIds, PriceSheet sheet,
        Dictionary<Guid, decimal?> pricesBefore, PortalPriceWrites newPrices, List<PortalMasterWrite> writes, List<string> changes, DateTimeOffset now, CancellationToken ct)
    {
        // Lines of a pack that is removed in the same form go with it; any other unit must be one of the product's.
        if (typed.Lines.FirstOrDefault(l => !unitIds.Contains(l.UnitId) && !typed.Shown.Contains(l)) is { } stray)
        {
            throw PortalCatalogException.At(stray, "A quantity price is for a unit this product is not sold by.");
        }

        var units = (await PortalUnit.ListAsync(store, tenantId, ct)).ToDictionary(u => u.Id);
        var rows = await store.PriceBreaksAsync(tenantId, input.Id, ct);
        var list = PortalPriceLists.AllStores(tenantId).Id;
        foreach (var unitId in unitIds)
        {
            if (!units.TryGetValue(unitId, out var unit))
            {
                continue;
            }

            var lines = typed.Lines.Where(l => l.UnitId == unitId).ToList();
            var shown = typed.Shown.Where(l => l.UnitId == unitId).ToHashSet();
            var current = PortalQuantityPrices.InForce(rows, list, unitId, now);
            var before = pricesBefore[unitId];
            var price = input.Prices.TryGetValue($"{sheet.Lists[0].Id}:{unitId}", out var typedPrice) && typedPrice is not null ? typedPrice : before;
            if (lines.Count == shown.Count && shown.SetEquals(lines))
            {
                if (price != before)
                {
                    PortalQuantityPrices.Check(current.Select(b => PortalBreak.Of(unitId, b)), unit, price);
                }

                continue;
            }

            var wanted = PortalQuantityPrices.Check(lines, unit, price);
            var added = PriceBreaks.Changes(current, wanted);
            if (added.Count == 0)
            {
                continue;
            }

            if (!shown.SetEquals(current.Select(b => PortalBreak.Of(unitId, b))))
            {
                throw new PortalCatalogException($"The quantity prices for {unit.Label} were changed on a counter while you were editing. Open the product again and redo your change.");
            }

            newPrices.AddBreaks(writes, unitId, added);
            changes.Add(PortalQuantityPrices.Words(unit.Label, wanted));
        }
    }

    private static PortalProductDetails? Details(string payload)
    {
        using var doc = JsonDocument.Parse(payload);
        return ProductPayload.Read(doc.RootElement) is not { } p ? null : new PortalProductDetails(p.Sku, p.TaxCategoryId, p.AllowPriceOverride,
            p.Units.Where(u => u.UnitId != p.BaseUnitId).Select(u => new PortalPack(u.UnitId, u.QuantityInBase.Value)).ToList(),
            p.Barcodes.Select(b => new PortalBarcode(b.Code, b.UnitId)).ToList(), p.BrandId,
            new PortalGadget(p.Gadget?.Serials ?? SerialTracking.None, p.Gadget?.Specs, p.Gadget?.Warranty?.ReplaceDays, p.Gadget?.Warranty?.Months, p.Gadget?.Warranty?.By));
    }

    /// <summary>Puts the packs, barcodes, SKU and tax into the record, after the devices' own rules agreed with them. The rest of the record stays.</summary>
    private async Task SetDetailsAsync(Guid tenantId, Guid id, JsonObject p, PortalProductDetails details, string name, string? receipt, Guid? category, bool active,
        DateTimeOffset now, CancellationToken ct)
    {
        RemoteProduct old;
        using (var doc = JsonDocument.Parse(p.ToJsonString()))
        {
            old = ProductPayload.Read(doc.RootElement) ?? throw new PortalCatalogException("This product's record is incomplete. Save it once on a counter.");
        }

        if (details.TaxCategoryId != old.TaxCategoryId && PortalNewProductHandler.Taxes(tenantId).All(t => t.Id != details.TaxCategoryId))
        {
            throw new PortalCatalogException("Choose VATable, VAT-exempt or zero-rated.");
        }

        var known = (await PortalUnit.ListAsync(store, tenantId, ct)).ToDictionary(u => u.Id, u => u.Words);
        var madeNow = details.NewPacks is { Count: > 0 } ? details.Packs.Where(u => !known.ContainsKey(u.UnitId)).ToList() : [];
        if (details.Packs.Except(madeNow).Any(u => !known.ContainsKey(u.UnitId)))
        {
            throw new PortalCatalogException("Choose a unit for each pack.");
        }

        foreach (var pack in details.Packs)
        {
            PortalNewProductHandler.CheckPack(pack, pack.Quantity, known.GetValueOrDefault(pack.UnitId)?.Label ?? "pack", known.GetValueOrDefault(old.BaseUnitId)?.Label ?? "base units");
        }

        var product = PortalNewProductHandler.Rule(() =>
        {
            foreach (var pack in details.Packs.Where(u => known.ContainsKey(u.UnitId)))
            {
                PackSizes.CheckHolds(known[pack.UnitId], pack.Quantity);
            }

            var packs = details.Packs.Select(u => (u.UnitId, u.Quantity)).ToList();
            if (packs.Where(u => known.ContainsKey(u.UnitId)).GroupBy(u => PackSizes.Label(u.UnitId, old.BaseUnitId, packs, known.GetValueOrDefault)).FirstOrDefault(g => g.Count() > 1) is { } twice)
            {
                throw new DomainException($"The product already has {twice.Key}.");
            }

            var made = new Product(id, tenantId, details.Sku, name, receipt, old.Type, old.BaseUnitId, details.TaxCategoryId, category, details.BrandId,
                details.AllowPriceOverride, now);
            made.ApplyRemote(old with
            {
                Sku = details.Sku, Name = name, ReceiptName = receipt, TaxCategoryId = details.TaxCategoryId, CategoryId = category,
                AllowPriceOverride = details.AllowPriceOverride, IsActive = active, BrandId = details.BrandId,
                Units = details.Packs.Select(u => (u.UnitId, new Quantity(u.Quantity))).Prepend((old.BaseUnitId, Quantity.One)).ToList(),
                Barcodes = details.Barcodes.Select(b => (b.Code, b.UnitId)).ToList(),
            }, 1, now);
            if (details.Gadget is { } typed)
            {
                made.SetGadgetDetails(typed.Serials, typed.Specs, typed.Warranty, now);
            }

            return made;
        });
        await PortalNewProductHandler.EnsureFreeAsync(store, tenantId, id, product.Sku, product.Barcodes.Select(b => b.Code), ct);
        // Only what differs is written, so an unchanged form makes no new version.
        if (product.Sku != old.Sku)
        {
            p["sku"] = product.Sku;
        }

        if (product.TaxCategoryId != old.TaxCategoryId)
        {
            p["taxCategoryId"] = product.TaxCategoryId.ToString();
        }

        if (product.BrandId != old.BrandId)
        {
            p["brandId"] = product.BrandId?.ToString();
        }

        if (product.AllowPriceOverride != old.AllowPriceOverride)
        {
            p["allowPriceOverride"] = product.AllowPriceOverride;
        }

        if (details.Gadget is not null)
        {
            var before = old.Gadget ?? new RemoteGadget(SerialTracking.None, null, null);
            if (product.SerialTracking != before.Serials)
            {
                p["serialTracking"] = product.SerialTracking.ToString();
                // An item still at the usual place of its kind moves along, as on a counter (Product.SetGadgetDetails).
                p["areas"] = product.Areas.ToString();
            }

            if (product.Specs != before.Specs)
            {
                p["specs"] = product.Specs;
            }

            if (product.Warranty != before.Warranty)
            {
                p["warrantyReplaceDays"] = product.WarrantyReplaceDays;
                p["warrantyMonths"] = product.WarrantyMonths;
                p["warrantyBy"] = product.WarrantyBy?.ToString();
            }
        }

        var packs = product.Units.Select(u => (u.UnitId, u.QuantityInBase)).ToHashSet();
        if (!packs.SetEquals(old.Units.Select(u => (u.UnitId, u.QuantityInBase)).Append((old.BaseUnitId, Quantity.One))))
        {
            p["units"] = JsonSerializer.SerializeToNode(product.Units.Select(u => new { u.UnitId, QuantityInBase = u.QuantityInBase.Value }), JsonSerializerOptions.Web);
        }

        if (!product.Barcodes.Select(b => (b.Code, b.UnitId)).ToHashSet().SetEquals(old.Barcodes.Select(b => (b.Code, b.UnitId))))
        {
            p["barcodes"] = JsonSerializer.SerializeToNode(product.Barcodes.Select(b => new { b.Code, b.UnitId }), JsonSerializerOptions.Web);
        }
    }

    private static PortalPrice? InForce(IReadOnlyList<PortalPrice> prices, Guid listId, Guid unitId, DateTimeOffset at) =>
        prices.Where(p => p.PriceListId == listId && p.UnitId == unitId && p.EffectiveFrom <= at)
            .OrderByDescending(p => p.EffectiveFrom).ThenByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).FirstOrDefault();

    private static Dictionary<Guid, string> Labels(JsonObject p, IReadOnlyDictionary<Guid, UnitWords> units)
    {
        var packs = (p["units"] as JsonArray ?? []).OfType<JsonObject>().Where(u => Id(u, "unitId") is not null)
            .Select(u => (Id(u, "unitId")!.Value, u["quantityInBase"]?.GetValue<decimal>() ?? 0)).ToList();
        return UnitIds(p).Distinct().ToDictionary(u => u, u => PackSizes.Label(u, Id(p, "baseUnitId") ?? Guid.Empty, packs, units.GetValueOrDefault));
    }

    private static IEnumerable<Guid> UnitIds(JsonObject p)
    {
        var baseUnit = Id(p, "baseUnitId");
        if (baseUnit is { } b)
        {
            yield return b;
        }

        if (p["units"] is JsonArray packs)
        {
            foreach (var u in packs.OfType<JsonObject>())
            {
                if (Id(u, "unitId") is { } id && id != baseUnit)
                {
                    yield return id;
                }
            }
        }
    }

    private static string Default(string name) => name.Length <= Product.ReceiptNameMaxLength ? name : name[..Product.ReceiptNameMaxLength].TrimEnd();

    private static string? Str(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static Guid? Id(JsonObject o, string name) => Str(o, name) is { } s && Guid.TryParse(s, out var g) && g != Guid.Empty ? g : null;
}
