using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Sales;

/// <summary>
/// One quantity price break of a product unit (append-only, effective-dated like prices): from
/// <see cref="MinQuantity"/> of the unit up, the price is <see cref="Price"/>. A row with a null price removes the
/// break from its effective date on.
/// </summary>
public sealed class PriceBreak : Entity, ITenantOwned
{
    public PriceBreak(Guid id, Guid tenantId, Guid priceListId, Guid productId, Guid unitId, Quantity minQuantity, Money? price,
        DateTimeOffset effectiveFrom, DateTimeOffset createdAt, Guid? createdBy)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        PriceListId = Guard.NotEmpty(priceListId, nameof(priceListId));
        ProductId = Guard.NotEmpty(productId, nameof(productId));
        UnitId = Guard.NotEmpty(unitId, nameof(unitId));
        if (minQuantity <= Quantity.Zero)
        {
            throw new DomainException("The minimum quantity of a price break must be more than zero.");
        }

        if (price is { } p && p <= Money.Zero)
        {
            throw new DomainException("A wholesale price must be more than zero.");
        }

        MinQuantity = minQuantity;
        Price = price;
        EffectiveFrom = Guard.Utc(effectiveFrom, nameof(effectiveFrom));
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
        CreatedBy = createdBy;
    }

    private PriceBreak() { }

    public Guid TenantId { get; private set; }

    public Guid PriceListId { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid UnitId { get; private set; }

    public Quantity MinQuantity { get; private set; }

    public Money? Price { get; private set; }

    public DateTimeOffset EffectiveFrom { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? CreatedBy { get; private set; }
}

/// <summary>How a sale prices its lines.</summary>
public enum PriceMode
{
    /// <summary>Retail price, or the best break the line's quantity reaches.</summary>
    Auto = 1,

    /// <summary>Every line at its first (lowest-quantity) break price, whatever the quantity.</summary>
    WholesaleAll = 2,
}

/// <summary>Where a sale line's price came from.</summary>
public enum LinePriceSource
{
    Retail = 1,
    Break = 2,
    WholesaleAll = 3,
    Override = 4,

    /// <summary>An add-on or set-meal choice priced by the add-on group (Sprint 08e), e.g. ₱0 when included.</summary>
    AddOn = 5,

    /// <summary>The service charge line (Sprint 08e Step 3), worked out from the food settings' percent.</summary>
    ServiceCharge = 6,

    /// <summary>The delivery channel's own price or marked-up price (Sprint 08e Step 4).</summary>
    Channel = 7,

    /// <summary>The price of a quotation, package, reservation or repair the sale was made from (Sprint 14).</summary>
    Agreed = 8,
}

public sealed record ActiveBreak(Quantity MinQuantity, Money Price);

public static class PriceBreaks
{
    /// <summary>Breaks of one product unit in force at <paramref name="at"/>, by minimum quantity.</summary>
    public static IReadOnlyList<ActiveBreak> InForce(IEnumerable<PriceBreak> rows, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return rows.Where(r => r.EffectiveFrom <= at)
            .GroupBy(r => r.MinQuantity)
            .Select(g => g.OrderByDescending(r => r.EffectiveFrom).ThenByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).First())
            .Where(r => r.Price is not null)
            .Select(r => new ActiveBreak(r.MinQuantity, r.Price!.Value))
            .OrderBy(b => b.MinQuantity)
            .ToList();
    }

    /// <summary>The line price for a quantity: AUTO takes the highest break reached, WHOLESALE ALL the first break.</summary>
    public static (Money Price, LinePriceSource Source) Apply(Money retail, IReadOnlyList<ActiveBreak> breaks, Quantity quantity, PriceMode mode)
    {
        ArgumentNullException.ThrowIfNull(breaks);
        if (breaks.Count == 0)
        {
            return (retail, LinePriceSource.Retail);
        }

        if (mode == PriceMode.WholesaleAll)
        {
            return (breaks[0].Price, LinePriceSource.WholesaleAll);
        }

        var reached = breaks.LastOrDefault(b => quantity >= b.MinQuantity);
        return reached is null ? (retail, LinePriceSource.Retail) : (reached.Price, LinePriceSource.Break);
    }
}
