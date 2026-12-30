using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Catalog;

/// <summary>
/// A price list. Each business has one default list (<see cref="BranchId"/> null) used by every store, and may give
/// a store its own list whose prices override the default. A service (docs/SPRINT-39.md) may have both as well: one for all
/// branches and one per branch.
/// </summary>
public sealed class PriceList : AuditableEntity, ITenantOwned
{
    public const string DefaultCode = "DEFAULT";

    public PriceList(Guid id, Guid tenantId, string code, string name, Guid? branchId, DateTimeOffset createdAt, Guid? createdBy = null,
        BusinessArea area = BusinessArea.None)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        Code = Guard.Code(code, "Price list code");
        Name = Guard.Required(name, "Price list name", 100);
        BranchId = branchId == Guid.Empty ? null : branchId;
        Area = area == BusinessArea.None || ServiceRules.IsOne(area) ? area : throw new DomainException("A price list is for one service.");
    }

    private PriceList() { }

    public Guid TenantId { get; private set; }

    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    /// <summary>Null for the business-wide default list.</summary>
    public Guid? BranchId { get; private set; }

    /// <summary>The service it is for; None = every service without a price of its own.</summary>
    public BusinessArea Area { get; private set; }

    public bool IsDefault => BranchId is null && Area == BusinessArea.None;
}

/// <summary>
/// One price of a product unit in a price list from <see cref="EffectiveFrom"/> on. Append-only: a price change adds
/// a new row, so history and future-dated changes are kept. Amounts include VAT unless the business says otherwise.
/// A store-list row with no amount means "use the default list again" from its effective date.
/// </summary>
public sealed class ProductPrice : Entity, ITenantOwned
{
    public ProductPrice(Guid id, Guid tenantId, Guid priceListId, Guid productId, Guid unitId, Money? amount,
        DateTimeOffset effectiveFrom, DateTimeOffset createdAt, Guid? createdBy)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        PriceListId = Guard.NotEmpty(priceListId, nameof(priceListId));
        ProductId = Guard.NotEmpty(productId, nameof(productId));
        UnitId = Guard.NotEmpty(unitId, nameof(unitId));
        if (amount is { IsNegative: true })
        {
            throw new DomainException("A price can't be negative.");
        }

        Amount = amount;
        EffectiveFrom = Guard.Utc(effectiveFrom, nameof(effectiveFrom));
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
        CreatedBy = createdBy;
    }

    private ProductPrice() { }

    public Guid TenantId { get; private set; }

    public Guid PriceListId { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid UnitId { get; private set; }

    /// <summary>Null on a store list = back to the default list's price.</summary>
    public Money? Amount { get; private set; }

    public DateTimeOffset EffectiveFrom { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? CreatedBy { get; private set; }
}

/// <summary>Where a resolved price came from.</summary>
public enum PriceSource
{
    StoreList = 1,
    DefaultList = 2,

    /// <summary>The service's own price, in all branches.</summary>
    ServiceList = 3,

    /// <summary>The service's own price in this branch.</summary>
    ServiceStoreList = 4,
}

public sealed record ResolvedPrice(Money Amount, PriceSource Source, DateTimeOffset EffectiveFrom, Guid PriceId);

/// <summary>Picks the price in force: the store list first, then the default list, by effective date.</summary>
public static class PriceResolver
{
    /// <param name="prices">Prices of one product unit, from any list.</param>
    /// <param name="storeListId">The store's own list, if it has one.</param>
    public static ResolvedPrice? Resolve(IEnumerable<ProductPrice> prices, Guid defaultListId, Guid? storeListId, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(prices);
        var list = prices as IReadOnlyCollection<ProductPrice> ?? prices.ToList();
        if (storeListId is { } storeId && InForce(list, storeId, at) is { Amount: { } storeAmount } store)
        {
            return new ResolvedPrice(storeAmount, PriceSource.StoreList, store.EffectiveFrom, store.Id);
        }

        return InForce(list, defaultListId, at) is { Amount: { } amount } d
            ? new ResolvedPrice(amount, PriceSource.DefaultList, d.EffectiveFrom, d.Id)
            : null;
    }

    /// <summary>Latest row of the list that has started; ties broken by the most recently created.</summary>
    public static ProductPrice? InForce(IEnumerable<ProductPrice> prices, Guid priceListId, DateTimeOffset at) =>
        prices.Where(p => p.PriceListId == priceListId && p.EffectiveFrom <= at)
            .OrderByDescending(p => p.EffectiveFrom)
            .ThenByDescending(p => p.CreatedAt)
            .ThenByDescending(p => p.Id)
            .FirstOrDefault();

    /// <summary>Changes that start after <paramref name="at"/>, soonest first.</summary>
    public static IReadOnlyList<ProductPrice> Scheduled(IEnumerable<ProductPrice> prices, Guid priceListId, DateTimeOffset at) =>
        prices.Where(p => p.PriceListId == priceListId && p.EffectiveFrom > at).OrderBy(p => p.EffectiveFrom).ToList();
}

/// <summary>
/// The price lists that count at one branch, and the price in force for a product in one of its services: the service's price in this
/// branch, the service's price, the branch's price, then the first price (docs/SPRINT-39.md).
/// </summary>
public sealed class PriceBook
{
    private readonly IReadOnlyList<PriceList> _lists;

    public PriceBook(IReadOnlyList<PriceList> lists, Guid branchId)
    {
        ArgumentNullException.ThrowIfNull(lists);
        _lists = lists;
        BranchId = branchId;
        Default = lists.FirstOrDefault(l => l.IsDefault);
        Store = lists.FirstOrDefault(l => l.BranchId == branchId && l.Area == BusinessArea.None);
    }

    public Guid BranchId { get; }

    public PriceList? Default { get; }

    public PriceList? Store { get; }

    /// <summary>The own list of a service: for this branch only, or for all branches.</summary>
    public PriceList? Of(BusinessArea service, bool thisBranch) => service == BusinessArea.None ? null
        : _lists.FirstOrDefault(l => l.Area == service && l.BranchId == (thisBranch ? BranchId : null));

    /// <param name="prices">Prices of one product unit, from any list.</param>
    /// <param name="service">Where it is sold; None = no service has a say.</param>
    public ResolvedPrice? Resolve(IEnumerable<ProductPrice> prices, BusinessArea service, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(prices);
        var rows = prices as IReadOnlyCollection<ProductPrice> ?? prices.ToList();
        return In(rows, Of(service, true), PriceSource.ServiceStoreList, at) ?? In(rows, Of(service, false), PriceSource.ServiceList, at)
            ?? In(rows, Store, PriceSource.StoreList, at) ?? In(rows, Default, PriceSource.DefaultList, at);
    }

    /// <summary>
    /// Whether the quantity prices (one table per product) count here: they belong to the product's first service, and to the others
    /// while these still use the first price.
    /// </summary>
    public static bool HasQuantityPrices(ResolvedPrice? price, BusinessArea service, BusinessArea home) =>
        service == home || price?.Source is not (PriceSource.ServiceList or PriceSource.ServiceStoreList);

    /// <summary>
    /// Whether a price typed in one service is that service's own: when several services use the product, or one has a price of its own already.
    /// A product of one service keeps the plain list, as before, and so does the first price of a unit: it is for all until another is set.
    /// </summary>
    /// <param name="prices">Prices of one product unit.</param>
    public bool KeepsServicePrices(IEnumerable<ProductPrice> prices, BusinessArea areas, BusinessArea active)
    {
        ArgumentNullException.ThrowIfNull(prices);
        var rows = prices as IReadOnlyCollection<ProductPrice> ?? prices.ToList();
        var used = areas & active;
        return rows.Any(p => p.PriceListId == Default?.Id && p.Amount is not null) && ((used != 0 && !ServiceRules.IsOne(used))
            || rows.Any(p => _lists.Any(l => l.Id == p.PriceListId && l.Area != BusinessArea.None)));
    }

    private static ResolvedPrice? In(IReadOnlyCollection<ProductPrice> prices, PriceList? list, PriceSource source, DateTimeOffset at) =>
        list is not null && PriceResolver.InForce(prices, list.Id, at) is { Amount: { } amount } p ? new ResolvedPrice(amount, source, p.EffectiveFrom, p.Id) : null;
}
