using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>
/// Bundles in a sale (docs/SPRINT-50.md): a cart line of 26 KG is sold as two lines, 25 KG at the bundle's price and 1 KG at the normal price, so each
/// line of the receipt, a return or a report has one price.
/// </summary>
public sealed partial class CartPricer
{
    private static (List<SaleLineDraft> Sold, IReadOnlyList<(int Start, int Count)> Spans) Sold(IReadOnlyList<SaleLineDraft> drafts,
        IReadOnlyList<IReadOnlyList<PricePart>?> split)
    {
        var sold = new List<SaleLineDraft>();
        var spans = new List<(int Start, int Count)>();
        for (var i = 0; i < drafts.Count; i++)
        {
            var start = sold.Count;
            var d = drafts[i].ParentLineNumber is { } parent ? drafts[i] with { ParentLineNumber = spans[parent - 1].Start + 1 } : drafts[i];
            sold.AddRange(split[i] is { } parts ? Parts(d, parts) : [d]);
            spans.Add((start, sold.Count - start));
        }

        return (sold, spans);
    }

    /// <summary>The line's discount and recipe cost are shared by amount and quantity; the last part takes the centavos that are left.</summary>
    private static IEnumerable<SaleLineDraft> Parts(SaleLineDraft line, IReadOnlyList<PricePart> parts)
    {
        var gross = parts.Sum(p => p.Gross.Amount);
        var (discount, cost) = (line.LineDiscount.Amount, line.RecipeCost.Amount);
        var picks = Share(line.Picks, parts);
        for (var i = 0; i < parts.Count; i++)
        {
            var (p, last) = (parts[i], i == parts.Count - 1);
            var less = last ? discount : SaleMath.Centavos(line.LineDiscount.Amount * p.Gross.Amount / gross);
            var spent = last ? cost : SaleMath.Centavos(line.RecipeCost.Amount * p.Quantity.Value / line.Quantity.Value);
            (discount, cost) = (discount - less, cost - spent);
            yield return line with
            {
                Quantity = p.Quantity,
                QuantityInBase = new Quantity(line.QuantityInBase.Value / line.Quantity.Value * p.Quantity.Value),
                UnitPrice = p.UnitPrice,
                PriceSource = p.BundleSize is null ? LinePriceSource.Retail : LinePriceSource.Bundle,
                BundleSize = p.BundleSize,
                BundleTotal = p.BundleTotal,
                LineDiscount = new Money(less),
                RecipeCost = new Money(spent),
                Picks = picks?[i],
                Note = i == 0 ? line.Note : null,
                MealName = i == 0 ? line.MealName : null,
            };
        }
    }

    /// <summary>What each SC/PWD on a group bill ordered, from the parts with the highest price first: the discount is then never smaller for them.</summary>
    private static List<SpecialPick>?[]? Share(IReadOnlyList<SpecialPick>? picks, IReadOnlyList<PricePart> parts)
    {
        if (picks is null)
        {
            return null;
        }

        var shared = new List<SpecialPick>?[parts.Count];
        var room = parts.Select(p => p.Quantity.Value).ToArray();
        foreach (var pick in picks)
        {
            var left = pick.Quantity;
            for (var i = parts.Count - 1; i >= 0 && left > 0; i--)
            {
                // What is over the line's quantity stays on the first part, where the sale refuses it.
                var take = i == 0 ? left : Math.Min(left, room[i]);
                if (take > 0)
                {
                    (shared[i] ??= []).Add(new SpecialPick(pick.Beneficiary, take));
                    room[i] -= take;
                    left -= take;
                }
            }
        }

        return shared;
    }
}
