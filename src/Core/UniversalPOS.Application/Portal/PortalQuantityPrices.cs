using System.Globalization;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Portal;

/// <summary>One line of the quantity prices form (docs/SPRINT-36.md): from this quantity of the unit up, each costs this much, in all branches.</summary>
/// <param name="Bundle">A bundle (docs/SPRINT-50.md): exactly <paramref name="From"/> of the unit cost <paramref name="Price"/> together.</param>
public sealed record PortalBreak(Guid UnitId, decimal From, decimal Price, bool Bundle = false)
{
    internal static PortalBreak Of(Guid unitId, ActiveBreak b) => new(unitId, b.MinQuantity.Value, (b.BundleTotal ?? b.Price).Amount, b.IsBundle);

    internal ActiveBreak Read() => Bundle ? ActiveBreak.Bundle(new Quantity(From), new Money(Price)) : new ActiveBreak(new Quantity(From), new Money(Price));
}

/// <param name="Shown">What the form showed when it was opened, to notice a change made on a counter meanwhile.</param>
public sealed record PortalBreaksSave(IReadOnlyList<PortalBreak> Lines, IReadOnlyList<PortalBreak> Shown);

/// <summary>
/// Quantity prices on the portal. The rules and the records are the devices' own: rows are only added, and they belong to the all-branches price list,
/// the only one from which the counters take quantity prices.
/// </summary>
internal static class PortalQuantityPrices
{
    public static IReadOnlyList<ActiveBreak> InForce(IEnumerable<PriceBreak> rows, Guid listId, Guid unitId, DateTimeOffset at) =>
        PriceBreaks.InForce(rows.Where(r => r.PriceListId == listId && r.UnitId == unitId), at);

    /// <summary>The checked lines of one unit.</summary>
    /// <param name="price">The unit's normal price in all branches: buying more must cost less than that.</param>
    public static IReadOnlyList<ActiveBreak> Check(IEnumerable<PortalBreak> lines, PortalUnit unit, decimal? price)
    {
        var sorted = lines.OrderBy(l => l.From).ToList();
        IReadOnlyList<ActiveBreak> breaks = [];
        for (var n = 1; n <= sorted.Count; n++) // one more each time: the first that the rules refuse is the line to mark
        {
            try
            {
                breaks = PriceBreaks.Checked(sorted.Take(n).Select(l => new TypedBreak(l.From, l.Price, l.Bundle)), unit.Label, unit.DecimalPlaces);
            }
            catch (DomainException ex)
            {
                throw PortalCatalogException.At(sorted[n - 1], $"Quantity prices for {unit.Label}: {ex.Message}");
            }
        }

        if (price is { } normal && breaks.FirstOrDefault(b => !b.IsBelow(new Money(normal))) is { } dear)
        {
            throw PortalCatalogException.At(Line(dear), string.Create(CultureInfo.InvariantCulture,
                $"{Words(unit.Label, dear)} is not lower than the normal price of ₱{normal:#,0.00}. Change one of the two."));
        }

        if (price is { } one && breaks.FirstOrDefault(b => b.MinQuantity.Value > 1 && b.BundleTotal is { } t && t.Amount < one) is { } each)
        {
            throw PortalCatalogException.At(Line(each), string.Create(CultureInfo.InvariantCulture,
                $"{Words(unit.Label, each)} is less than one {unit.Label} costs. Type the price of all {each.MinQuantity.Value:0.####} together."));
        }

        return breaks;

        PortalBreak Line(ActiveBreak b) => sorted.First(l => l.From == b.MinQuantity.Value);
    }

    /// <summary>Branches whose own normal price is below a quantity price: that quantity price is not used there (PriceBreaks.Apply).</summary>
    public static IReadOnlyList<string> Notes(IEnumerable<PortalPriceCell> cells, IReadOnlyList<PortalBreak> breaks) =>
        cells.Where(c => c.StoreId is not null && c.Amount is not null)
            .Select(c => (Cell: c, Break: breaks.Where(b => b.UnitId == c.UnitId && (b.Bundle ? !b.Read().IsBelow(new Money(c.Amount!.Value)) : b.Price > c.Amount)).OrderBy(b => b.From).FirstOrDefault()))
            .Where(x => x.Break is not null)
            .Select(x => string.Create(CultureInfo.InvariantCulture,
                $"{x.Cell.ListName} are lower: ₱{x.Cell.Amount:#,0.00} per {x.Cell.Unit}, so {(x.Break!.Bundle ? $"{x.Break.From:0.####} {x.Cell.Unit} for ₱{x.Break.Price:#,0.00}" : $"the ₱{x.Break.Price:#,0.00} from {x.Break.From:0.####} up")} is not used there. The counter charges the lower price."))
            .ToList();

    public static string Words(string unit, IReadOnlyList<ActiveBreak> breaks) =>
        breaks.Count == 0 ? $"no quantity prices for {unit}" : "quantity prices " + string.Join(", ", breaks.Select(b => Words(unit, b)));

    private static string Words(string unit, ActiveBreak b) =>
        b.BundleTotal is { } total ? string.Create(CultureInfo.InvariantCulture, $"{b.MinQuantity.Value:0.####} {unit} for ₱{total.Amount:#,0.00}")
            : string.Create(CultureInfo.InvariantCulture, $"{b.MinQuantity.Value:0.####} {unit} and up at ₱{b.Price.Amount:#,0.00}");
}
