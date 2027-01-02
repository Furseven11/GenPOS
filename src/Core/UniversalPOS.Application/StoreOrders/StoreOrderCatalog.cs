using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.StoreOrders;

/// <summary>One thing a customer can order: a product in one unit.</summary>
/// <param name="Left">Base units nobody else has; null when the store doesn't count them. Never told to a customer.</param>
internal sealed record StoreCatalogItem(string Key, Guid ProductId, Guid UnitId, string Name, decimal Price, string? Photo, Guid? CategoryId, BusinessArea Area,
    bool Counted, decimal UnitInBase, decimal? Left)
{
    public bool SoldOut => Left < UnitInBase;
}

/// <summary>The Store's items as customers of the QR page see them: active, with a price, sold in this branch, in whole numbers.</summary>
internal sealed class StoreOrderCatalog(IProductRepository products, ICategoryRepository categories, IUnitRepository units, IPriceListRepository priceLists,
    IPriceRepository prices, IStockRepository stock, CartPricer pricer, StoreHolds holds, IClock clock)
{
    private const int MaxProducts = 5_000;

    public static string KeyOf(Guid product, Guid unit) => $"{product:N}.{unit:N}";

    public async Task<bool> IsStoreOnAsync(Guid tenantId, CancellationToken ct) => (await pricer.ModulesAsync(tenantId, ct)).Store;

    /// <param name="only">These products; null = all.</param>
    public async Task<IReadOnlyList<StoreCatalogItem>> ItemsAsync(Actor actor, IReadOnlyCollection<Guid>? only, Guid? exceptOrder, CancellationToken ct)
    {
        var active = BusinessAreas.Active(await pricer.ModulesAsync(actor.TenantId, ct));
        var filter = new AreaFilter(BusinessArea.Store, active);
        var found = only is null
            ? await products.SearchAsync(new ProductSearch(actor.TenantId, null, null, false, MaxProducts, null, ProductType.Menu, filter, Branch: actor.BranchId), ct)
            : await products.ListByIdsAsync(only, ct);
        var list = found.Where(p => p.TenantId == actor.TenantId && p.IsActive && p.Type is ProductType.Stock or ProductType.NonStock && p.SerialTracking == SerialTracking.None
            && p.IsSoldAt(actor.BranchId) && filter.Includes(p.Areas)).ToList();
        if (list.Count == 0)
        {
            return [];
        }

        var now = clock.UtcNow;
        var ids = list.Select(p => p.Id).ToList();
        var unitMap = (await units.ListAsync(actor.TenantId, ct)).ToDictionary(u => u.Id);
        var book = new PriceBook(await priceLists.ListAsync(actor.TenantId, ct), actor.BranchId);
        var priceRows = (await prices.ListForProductsAsync(ids, ct)).ToLookup(p => (p.ProductId, p.UnitId));
        var places = list.ToDictionary(p => p.Id, p => ServiceRules.Place(ServiceRules.OnSellTill(active, p.Areas), p.Areas, active));
        var balances = await stock.ListAtAsync(actor.BranchId, places, ct);
        var held = await holds.ReadAsync(actor.DeviceId, exceptOrder, ct);
        var items = new List<StoreCatalogItem>();
        foreach (var p in list)
        {
            var counted = p.Type == ProductType.Stock;
            var left = counted && balances.TryGetValue(p.Id, out var b) ? b.OnHand.Value - held.GetValueOrDefault((p.Id, places[p.Id])) : (decimal?)null;
            var priced = p.Units.OrderBy(u => u.QuantityInBase).Where(u => unitMap.ContainsKey(u.UnitId))
                .Select(u => (Unit: unitMap[u.UnitId], InBase: u.QuantityInBase.Value, Price: book.Resolve(priceRows[(p.Id, u.UnitId)], places[p.Id], now)?.Amount.Amount ?? 0m))
                .Where(u => u.Price > 0).ToList();

            // "Rice (Kilo)" and "Rice (Sack)", but plain "Sardines" when there is only the piece.
            var plain = priced.Count == 1 && priced[0].Unit.DecimalPlaces == 0;
            items.AddRange(priced.Select(u => new StoreCatalogItem(KeyOf(p.Id, u.Unit.Id), p.Id, u.Unit.Id, plain ? p.Name : $"{p.Name} ({u.Unit.Name})", u.Price, p.ImageFile,
                p.CategoryId, places[p.Id], counted, u.InBase, left)));
        }

        return items;
    }

    public async Task<StoreMenu> MenuAsync(Actor actor, CancellationToken ct)
    {
        var items = await ItemsAsync(actor, null, null, ct);
        var all = await categories.ListAsync(actor.TenantId, ct);
        var top = CategoryTree.TopLevel(all, items.Where(i => i.CategoryId is not null).Select(i => i.CategoryId!.Value));
        var (parents, shown) = (all.ToDictionary(c => c.Id, c => c.ParentId), top.Select(c => c.Id).ToHashSet());
        string? Group(Guid? category)
        {
            var at = category;
            for (var i = 0; i < 5 && at is { } id && parents.GetValueOrDefault(id) is { } parent; i++)
            {
                at = parent;
            }

            return at is { } found && shown.Contains(found) ? found.ToString("N") : null;
        }

        return new StoreMenu(top.Select(c => new StoreMenuCategory(c.Id.ToString("N"), c.Name)).ToList(),
            items.Select(i => new StoreMenuItem(i.Key, i.Name, i.Price, i.Photo, i.SoldOut, Group(i.CategoryId))).ToList());
    }
}
