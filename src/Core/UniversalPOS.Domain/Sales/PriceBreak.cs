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
    public const int MaxPerUnit = 5;

    /// <summary>The breaks typed for one unit, checked and by minimum quantity. A larger quantity always has a lower price.</summary>
    public static IReadOnlyList<ActiveBreak> Checked(IEnumerable<(decimal MinQuantity, decimal Price)> typed, string unitCode, int decimalPlaces)
    {
        ArgumentNullException.ThrowIfNull(typed);
        var wanted = typed.OrderBy(b => b.MinQuantity).ToList();
        if (wanted.Count > MaxPerUnit)
        {
            throw new DomainException($"At most {MaxPerUnit} price breaks per unit.");
        }

        if (wanted.Any(b => b.MinQuantity <= 0 || b.Price <= 0))
        {
            throw new DomainException("Each price break needs a quantity and a price more than zero.");
        }

        if (wanted.Select(b => b.MinQuantity).Distinct().Count() != wanted.Count)
        {
            throw new DomainException("Two price breaks have the same quantity.");
        }

        if (wanted.Zip(wanted.Skip(1)).Any(x => x.Second.Price >= x.First.Price))
        {
            throw new DomainException("A larger quantity should have a lower price.");
        }

        if (wanted.Any(b => decimal.Round(b.MinQuantity, decimalPlaces) != b.MinQuantity))
        {
            throw new DomainException($"{unitCode} takes at most {decimalPlaces} decimals.");
        }

        return wanted.Select(b => new ActiveBreak(new Quantity(b.MinQuantity), new Money(b.Price))).ToList();
    }

    /// <summary>The rows to add so that <paramref name="wanted"/> replaces <paramref name="current"/>; a null price removes that break.</summary>
    public static IReadOnlyList<(Quantity MinQuantity, Money? Price)> Changes(IReadOnlyList<ActiveBreak> current, IReadOnlyList<ActiveBreak> wanted) =>
        [
            .. wanted.Where(w => !current.Contains(w)).Select(w => (w.MinQuantity, (Money?)w.Price)),
            .. current.Where(c => wanted.All(w => w.MinQuantity != c.MinQuantity)).Select(c => (c.MinQuantity, (Money?)null)),
        ];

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

    /// <summary>The breaks that are cheaper than the normal price. A branch's own price can be below some of them; those never apply there.</summary>
    public static IReadOnlyList<ActiveBreak> Cheaper(IReadOnlyList<ActiveBreak> breaks, Money retail)
    {
        ArgumentNullException.ThrowIfNull(breaks);
        return breaks.Where(b => b.Price < retail).ToList();
    }

    /// <summary>
    /// The line price for a quantity: AUTO takes the highest break reached, WHOLESALE ALL the first break. Never more than the normal price
    /// (owner, Dec 29, 2026; docs/SPRINT-36.md).
    /// </summary>
    public static (Money Price, LinePriceSource Source) Apply(Money retail, IReadOnlyList<ActiveBreak> breaks, Quantity quantity, PriceMode mode)
    {
        ArgumentNullException.ThrowIfNull(breaks);
        var (reached, source) = mode == PriceMode.WholesaleAll
            ? (breaks.FirstOrDefault(), LinePriceSource.WholesaleAll)
            : (breaks.LastOrDefault(b => quantity >= b.MinQuantity), LinePriceSource.Break);
        return reached is null || reached.Price >= retail ? (retail, LinePriceSource.Retail) : (reached.Price, source);
    }
}
