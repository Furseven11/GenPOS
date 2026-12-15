using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Catalog;

/// <summary>
/// A price list. Each business has one default list (<see cref="BranchId"/> null) used by every store, and may give
/// a store its own list whose prices override the default.
/// </summary>
public sealed class PriceList : AuditableEntity, ITenantOwned
{
    public const string DefaultCode = "DEFAULT";

    public PriceList(Guid id, Guid tenantId, string code, string name, Guid? branchId, DateTimeOffset createdAt, Guid? createdBy = null)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        Code = Guard.Code(code, "Price list code");
        Name = Guard.Required(name, "Price list name", 100);
        BranchId = branchId == Guid.Empty ? null : branchId;
    }

    private PriceList() { }

    public Guid TenantId { get; private set; }

    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    /// <summary>Null for the business-wide default list.</summary>
    public Guid? BranchId { get; private set; }

    public bool IsDefault => BranchId is null;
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
