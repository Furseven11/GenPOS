using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Sales;

/// <summary>
/// One quantity price break of a product unit (append-only, effective-dated like prices): from
/// <see cref="MinQuantity"/> of the unit up, the price is <see cref="Price"/>. A row with a null price removes the
/// break from its effective date on. A row with a <see cref="BundleTotal"/> is a bundle instead: exactly that many cost that much together, and
/// anything over it is at the normal price (docs/SPRINT-50.md). It has no <see cref="Price"/>, so a version of the app that does not know bundles
/// reads it as no quantity price and charges the normal one.
/// </summary>
public sealed class PriceBreak : Entity, ITenantOwned
{
    public PriceBreak(Guid id, Guid tenantId, Guid priceListId, Guid productId, Guid unitId, Quantity minQuantity, Money? price,
        DateTimeOffset effectiveFrom, DateTimeOffset createdAt, Guid? createdBy, Money? bundleTotal = null)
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

        if (bundleTotal is { } t && (t <= Money.Zero || price is not null))
        {
            throw new DomainException("A bundle has one price, more than zero.");
        }

        MinQuantity = minQuantity;
        Price = price;
        BundleTotal = bundleTotal;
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

    /// <summary>What <see cref="MinQuantity"/> costs together, when this is a bundle.</summary>
    public Money? BundleTotal { get; private set; }

    public DateTimeOffset EffectiveFrom { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? CreatedBy { get; private set; }

    /// <summary>An older version of the app read this same record without its bundle price.</summary>
    public void TakeBundleTotal(Money total)
    {
        if (Price is null && BundleTotal is null && total > Money.Zero)
        {
            BundleTotal = total;
        }
    }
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

    /// <summary>A bundle: a set quantity at a set total (docs/SPRINT-50.md).</summary>
    Bundle = 9,
}

/// <param name="Price">Price of one. Of a bundle it is rounded and only for comparing; the line is charged from <paramref name="BundleTotal"/>.</param>
/// <param name="BundleTotal">Set for a bundle: what exactly <paramref name="MinQuantity"/> costs together.</param>
public sealed record ActiveBreak(Quantity MinQuantity, Money Price, Money? BundleTotal = null)
{
    public bool IsBundle => BundleTotal is not null;

    public static ActiveBreak Bundle(Quantity size, Money total) => new(size, new Money(total.Amount / size.Value), total);

    /// <summary>Cheaper than buying the same at the normal price.</summary>
    public bool IsBelow(Money normal) => BundleTotal is { } total ? total < SaleMath.Gross(normal, MinQuantity) : Price < normal;
}

/// <summary>A quantity price as typed: <paramref name="Price"/> is for each, or for all of it together when it is a bundle.</summary>
public readonly record struct TypedBreak(decimal MinQuantity, decimal Price, bool Bundle = false);

/// <summary>A change to save: one of the prices is set, or neither to end the quantity price.</summary>
public readonly record struct BreakChange(Quantity MinQuantity, Money? Price, Money? BundleTotal = null);

/// <summary>A part of a line with its own price: some whole bundles of one size, or what is left at the normal price.</summary>
/// <param name="BundleSize">How many one bundle holds; null for the part at the normal price.</param>
public sealed record PricePart(Quantity Quantity, Money UnitPrice, Money Gross, Quantity? BundleSize = null, Money? BundleTotal = null);

public static class PriceBreaks
{
    public const int MaxPerUnit = 5;

    /// <summary>The breaks typed for one unit, checked and by minimum quantity. A larger quantity always has a lower price.</summary>
    public static IReadOnlyList<ActiveBreak> Checked(IEnumerable<TypedBreak> typed, string unitCode, int decimalPlaces)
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

        if (wanted.Select(b => b.Bundle).Distinct().Count() > 1)
        {
            throw new DomainException($"Use one kind of price for {unitCode}: \"this many or more\" or bundles, not both.");
        }

        if (wanted.Any(b => b.Bundle && SaleMath.Centavos(b.Price) != b.Price))
        {
            throw new DomainException("A bundle price takes at most 2 decimals.");
        }

        if (wanted.Zip(wanted.Skip(1)).Any(x => x.First.Bundle && x.Second.Price / x.Second.MinQuantity > x.First.Price / x.First.MinQuantity))
        {
            throw new DomainException("A larger bundle should not cost more for each than a smaller one.");
        }

        if (wanted.Zip(wanted.Skip(1)).Any(x => !x.First.Bundle && x.Second.Price >= x.First.Price))
        {
            throw new DomainException("A larger quantity should have a lower price.");
        }

        if (wanted.Any(b => decimal.Round(b.MinQuantity, decimalPlaces) != b.MinQuantity))
        {
            throw new DomainException($"{unitCode} takes at most {decimalPlaces} decimals.");
        }

        return wanted.Select(b => b.Bundle ? ActiveBreak.Bundle(new Quantity(b.MinQuantity), new Money(b.Price))
            : new ActiveBreak(new Quantity(b.MinQuantity), new Money(b.Price))).ToList();
    }

    /// <summary>The rows to add so that <paramref name="wanted"/> replaces <paramref name="current"/>; a null price removes that break.</summary>
    public static IReadOnlyList<BreakChange> Changes(IReadOnlyList<ActiveBreak> current, IReadOnlyList<ActiveBreak> wanted) =>
        [
            .. wanted.Where(w => !current.Contains(w)).Select(w => new BreakChange(w.MinQuantity, w.IsBundle ? null : w.Price, w.BundleTotal)),
            .. current.Where(c => wanted.All(w => w.MinQuantity != c.MinQuantity)).Select(c => new BreakChange(c.MinQuantity, null)),
        ];

    /// <summary>Breaks of one product unit in force at <paramref name="at"/>, by minimum quantity.</summary>
    public static IReadOnlyList<ActiveBreak> InForce(IEnumerable<PriceBreak> rows, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return rows.Where(r => r.EffectiveFrom <= at)
            .GroupBy(r => r.MinQuantity)
            .Select(g => g.OrderByDescending(r => r.EffectiveFrom).ThenByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).First())
            .Where(r => r.Price is not null || r.BundleTotal is not null)
            .Select(r => r.BundleTotal is { } total ? ActiveBreak.Bundle(r.MinQuantity, total) : new ActiveBreak(r.MinQuantity, r.Price!.Value))
            .OrderBy(b => b.MinQuantity)
            .ToList();
    }

    /// <summary>The breaks that are cheaper than the normal price. A branch's own price can be below some of them; those never apply there.</summary>
    public static IReadOnlyList<ActiveBreak> Cheaper(IReadOnlyList<ActiveBreak> breaks, Money retail)
    {
        ArgumentNullException.ThrowIfNull(breaks);
        return breaks.Where(b => b.IsBelow(retail)).ToList();
    }

    /// <summary>
    /// The line price for a quantity: AUTO takes the highest break reached, WHOLESALE ALL the first break. Never more than the normal price
    /// (owner, Dec 29, 2026; docs/SPRINT-36.md). Bundles are not for here: see <see cref="Split"/>.
    /// </summary>
    public static (Money Price, LinePriceSource Source) Apply(Money retail, IReadOnlyList<ActiveBreak> breaks, Quantity quantity, PriceMode mode)
    {
        ArgumentNullException.ThrowIfNull(breaks);
        breaks = breaks.Where(b => !b.IsBundle).ToList();
        var (reached, source) = mode == PriceMode.WholesaleAll
            ? (breaks.FirstOrDefault(), LinePriceSource.WholesaleAll)
            : (breaks.LastOrDefault(b => quantity >= b.MinQuantity), LinePriceSource.Break);
        return reached is null || reached.Price >= retail ? (retail, LinePriceSource.Retail) : (reached.Price, source);
    }

    /// <summary>
    /// A quantity in whole bundles, the largest first, and the rest at the normal price: 26 KG = 25 KG at ₱1,020 + 1 KG at ₱44 (owner, Jan 2, 2027).
    /// A bundle that is not cheaper than the normal price is not used. Null when no bundle fits.
    /// </summary>
    public static IReadOnlyList<PricePart>? Split(Money retail, IReadOnlyList<ActiveBreak> breaks, Quantity quantity)
    {
        ArgumentNullException.ThrowIfNull(breaks);
        var parts = new List<PricePart>();
        var left = quantity.Value;
        foreach (var b in breaks.Where(b => b.IsBundle && b.IsBelow(retail)).OrderByDescending(b => b.MinQuantity))
        {
            var sets = decimal.Floor(left / b.MinQuantity.Value);
            if (sets >= 1)
            {
                parts.Add(new PricePart(new Quantity(sets * b.MinQuantity.Value), b.Price, new Money(sets * b.BundleTotal!.Value.Amount), b.MinQuantity, b.BundleTotal));
                left -= sets * b.MinQuantity.Value;
            }
        }

        if (parts.Count == 0)
        {
            return null;
        }

        if (left > 0)
        {
            var rest = new Quantity(left);
            parts.Add(new PricePart(rest, retail, SaleMath.Gross(retail, rest)));
        }

        return parts;
    }

    /// <summary>"₱1,064 worth": the quantity in the bundles the amount pays for, the largest first, and the amount that is left for loose units.</summary>
    public static (Quantity InBundles, decimal Left) ForAmount(Money retail, IReadOnlyList<ActiveBreak> breaks, decimal amount)
    {
        ArgumentNullException.ThrowIfNull(breaks);
        var quantity = 0m;
        foreach (var b in breaks.Where(b => b.IsBundle && b.IsBelow(retail)).OrderByDescending(b => b.MinQuantity))
        {
            var sets = decimal.Floor(amount / b.BundleTotal!.Value.Amount);
            quantity += sets * b.MinQuantity.Value;
            amount -= sets * b.BundleTotal.Value.Amount;
        }

        return (new Quantity(quantity), amount);
    }
}
