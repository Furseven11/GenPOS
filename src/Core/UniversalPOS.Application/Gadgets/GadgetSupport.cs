using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Sales;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Gadgets;

/// <param name="Price">Null = the store's price today.</param>
public sealed record AgreedLineInput(Guid ProductId, Guid UnitId, decimal Quantity, decimal? Price = null, string? Slot = null,
    IReadOnlyList<string>? Serials = null);

/// <summary>Where and when: the parts every slip and list of the module needs.</summary>
internal sealed record StorePlace(string Business, string Store, string? Address, TimeZoneInfo Zone, DateTimeOffset Now)
{
    public DateOnly Today => StoreTime.Day(Now, Zone);

    public DateTimeOffset Local(DateTimeOffset utc) => StoreTime.ToLocal(utc, Zone);
}

/// <summary>Reads shared by the quotation, reservation, job order and installment handlers.</summary>
public sealed class GadgetSupport(
    Licensing.LicenceGate licences,
    IFoodSettingsRepository foodSettings,
    IBusinessSettingsStore settings,
    IBranchRepository branches,
    IBusinessProfileRepository profiles,
    IUserRepository users,
    IProductRepository products,
    IUnitRepository units,
    ICategoryRepository categories,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    IPriceBreakRepository priceBreaks,
    IStockRepository stock,
    IGadgetRepository gadgets,
    SerialLedger ledger,
    IClock clock)
{
    internal DateTimeOffset Now => clock.UtcNow;

    internal async Task<GadgetSettings> SettingsAsync(Guid tenantId, CancellationToken ct) =>
        await settings.GetAsync<GadgetSettings>(tenantId, GadgetSettings.Key, ct) ?? GadgetSettings.Default;

    /// <summary>New documents need the module; what was already made can always be finished.</summary>
    internal async Task EnsureOnAsync(Guid tenantId, CancellationToken ct)
    {
        await licences.EnsureFeatureAsync(Domain.Licensing.PlanFeatures.Gadgets, ct);
        if (!(await licences.ModulesAsync(foodSettings, tenantId, ct)).Gadgets)
        {
            throw new ValidationException("Computers and gadgets is off for this branch. It can be turned on in App settings › What does this branch sell?");
        }

        await licences.EnsureCanSellAsync(ct);
    }

    internal async Task<StorePlace> PlaceAsync(Actor actor, CancellationToken ct)
    {
        var branch = await branches.GetAsync(actor.BranchId, ct);
        var profile = await profiles.GetByTenantAsync(actor.TenantId, ct);
        var zone = StoreTime.Zone(branch?.TimeZone);
        return new StorePlace(profile?.DisplayName ?? "Store", branch?.Name ?? string.Empty, branch?.Address, zone, clock.UtcNow);
    }

    internal async Task<string?> NameAsync(Guid userId, CancellationToken ct) => (await users.GetAsync(userId, ct))?.DisplayName;

    internal async Task<Product> ProductAsync(Actor actor, Guid productId, CancellationToken ct) =>
        await products.GetAsync(productId, ct) is { } p && p.TenantId == actor.TenantId ? p : throw new ValidationException("Product not found.");

    /// <summary>The product's own warranty, or the nearest category's.</summary>
    internal async Task<WarrantyTerms?> WarrantyAsync(Actor actor, Product product, CancellationToken ct) =>
        product.Warranty ?? NearestWarranty(product.CategoryId, (await categories.ListAsync(actor.TenantId, ct)).ToDictionary(c => c.Id));

    private static WarrantyTerms? NearestWarranty(Guid? categoryId, IReadOnlyDictionary<Guid, Category> all)
    {
        for (var i = 0; i < 10 && categoryId is { } id && all.TryGetValue(id, out var category); i++)
        {
            if (category.Warranty is { } terms)
            {
                return terms;
            }

            categoryId = category.ParentId;
        }

        return null;
    }

    /// <summary>
    /// Turns chosen items into agreed lines with a snapshot of name, unit and price. <c>NeedsPriceRight</c> is true when a stock
    /// item is agreed below the store's price: that needs the same right as changing a price at the till.
    /// </summary>
    /// <param name="agreedBefore">Prices of an earlier document of the store, which may be kept.</param>
    internal async Task<(IReadOnlyList<AgreedLine> Lines, bool NeedsPriceRight)> LinesAsync(Actor actor, IReadOnlyList<AgreedLineInput>? inputs,
        IReadOnlyList<AgreedLine>? agreedBefore, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var ids = (inputs ?? []).Select(i => i.ProductId).Distinct().ToList();
        var productMap = (await products.ListByIdsAsync(ids, ct)).Where(p => p.TenantId == actor.TenantId).ToDictionary(p => p.Id);
        var unitMap = (await units.ListAsync(actor.TenantId, ct)).ToDictionary(u => u.Id);
        var lists = await priceLists.ListAsync(actor.TenantId, ct);
        var book = new PriceBook(lists, actor.BranchId);
        var defaultList = book.Default;
        var active = Catalog.BusinessAreas.Active(await licences.ModulesAsync(foodSettings, actor.TenantId, ct));
        var priceRows = (await prices.ListForProductsAsync(ids, ct)).ToLookup(p => (p.ProductId, p.UnitId));
        var breakRows = (await priceBreaks.ListForProductsAsync(ids, ct)).ToLookup(b => (b.ProductId, b.UnitId));
        var lines = new List<AgreedLine>();
        var needsRight = false;
        foreach (var input in inputs ?? [])
        {
            if (!productMap.TryGetValue(input.ProductId, out var product) || !product.IsActive)
            {
                throw new ValidationException("An item was not found or is inactive.");
            }

            if (!product.HasUnit(input.UnitId) || !unitMap.TryGetValue(input.UnitId, out var unit))
            {
                throw new ValidationException($"{product.Name}: this unit is not set up for the product.");
            }

            var quantity = Rule(() => new Quantity(input.Quantity));
            if (quantity <= Quantity.Zero || !unit.Allows(quantity))
            {
                throw new ValidationException($"{product.Name}: check the quantity.");
            }

            var place = ServiceRules.Place(ServiceRules.OnSellTill(active, product.Areas), product.Areas, active);
            var retail = book.Resolve(priceRows[(product.Id, unit.Id)], place, now);
            var today = retail is null ? (decimal?)null
                : defaultList is null || !PriceBook.HasQuantityPrices(retail, place, ServiceRules.Home(product.Areas, active)) ? retail.Amount.Amount
                : PriceBreaks.Apply(retail.Amount, PriceBreaks.InForce(breakRows[(product.Id, unit.Id)].Where(b => b.PriceListId == defaultList.Id), now),
                    quantity, PriceMode.Auto).Item1.Amount;
            var price = input.Price ?? today ?? throw new ValidationException($"{product.Name} has no price. Enter one.");
            var known = agreedBefore?.Any(a => a.ProductId == product.Id && a.UnitId == unit.Id && a.Price == price) == true;
            needsRight |= !known && product.Type == ProductType.Stock && (today is null || price < today);
            var serials = product.SerialTracking == SerialTracking.None ? []
                : await ledger.ReadAsync(actor.BranchId, product.Id, product.Name, product.SerialTracking, input.Serials, ct);
            var inBase = quantity.Value * product.QuantityInBase(unit.Id).Value;
            SerialLedger.CheckCount(product.Name, serials.Count, inBase, exact: false);
            lines.Add(new AgreedLine(product.Id, unit.Id, product.Sku, product.ReceiptName, product.UnitLabel(unit.Id, unitMap), quantity.Value, inBase, price, input.Slot,
                serials.Count == 0 ? null : serials.Select(s => s.Text).ToList(), product.Type == ProductType.Stock));
        }

        return (lines, needsRight);
    }

    /// <summary>Per product, base units kept for customers with a deposit, without <paramref name="except"/>.</summary>
    internal async Task<IReadOnlyDictionary<Guid, decimal>> HeldAsync(Guid branchId, Guid? except, CancellationToken ct) =>
        (await gadgets.ListReservationsAsync(branchId, null, openOnly: true, 500, ct))
        .Where(r => r.HoldsStock && r.Id != except).SelectMany(r => r.Lines).Where(l => l.TracksStock)
        .GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => l.QuantityInBase));

    /// <summary>In the service that sells the product on the Sell screen (docs/SPRINT-39.md).</summary>
    internal async Task<IReadOnlyDictionary<Guid, decimal>> OnHandAsync(Actor actor, IReadOnlyCollection<Guid> productIds, CancellationToken ct) =>
        (await stock.ListAtAsync(actor.BranchId, await PlacesAsync(actor, productIds, ct), ct)).ToDictionary(b => b.Key, b => b.Value.OnHand.Value);

    /// <summary>Per product the service whose stock counts for quotes, reservations and warranty.</summary>
    internal async Task<IReadOnlyDictionary<Guid, BusinessArea>> PlacesAsync(Actor actor, IReadOnlyCollection<Guid> productIds, CancellationToken ct)
    {
        var active = Catalog.BusinessAreas.Active(await licences.ModulesAsync(foodSettings, actor.TenantId, ct));
        return (await products.ListByIdsAsync(productIds.Distinct().ToList(), ct)).Where(p => p.TenantId == actor.TenantId)
            .ToDictionary(p => p.Id, p => ServiceRules.Place(ServiceRules.OnSellTill(active, p.Areas), p.Areas, active));
    }

    /// <summary>The cart that sells these lines at their agreed prices. Units already chosen come along.</summary>
    internal static IReadOnlyList<CartLineInput> CartLines(IReadOnlyList<AgreedLine> lines) =>
        lines.Select((l, i) => new CartLineInput(l.ProductId, l.UnitId, l.Quantity, Serials: l.Serials, AgreedLine: i)).ToList();
}
