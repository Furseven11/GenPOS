using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Reports;

/// <summary>One product's stock in one service of one branch. Stock is never added up before this, because every place has its own cost.</summary>
public readonly record struct StockPlace(Guid BranchId, Guid ProductId, BusinessArea Area);

/// <summary>What a place has now.</summary>
public sealed record InventoryBalance(StockPlace Place, decimal OnHand, decimal AverageCost);

/// <summary>The stock changes of one kind at a place, added up.</summary>
/// <param name="After">They happened after the last day of the report.</param>
/// <param name="Times">How many, less the ones that were taken back.</param>
public sealed record InventoryFlow(StockPlace Place, string Type, bool After, decimal Quantity, int Times);

/// <summary>One stock change before the end of the report, oldest first, to work out what the goods cost then.</summary>
public sealed record InventoryCostStep(StockPlace Place, string Type, decimal Quantity, decimal UnitCost, bool TakesBack);

public sealed record InventoryItem(Guid ProductId, string Sku, string Name, string? Category, string? Unit, bool Listed);

/// <param name="Added">Came in: opening stock, deliveries, goods from another branch or service, added by hand, opened sacks.</param>
/// <param name="Sold">Sold or used in a dish that was sold, as a positive number; voided sales are off.</param>
/// <param name="OutReturn">Everything else that left (negative) or came back (positive).</param>
/// <param name="Ending">Beginning + added - sold + out/return: what the records say, before what a count corrected.</param>
/// <param name="Variance">What the counts of the period corrected; null when it was not counted.</param>
/// <param name="Cost">Average cost of one unit at the end; null when none is known.</param>
public sealed record InventoryValueRow(Guid ProductId, string Sku, string Name, string? Category, string? Unit, decimal Beginning, decimal Added, decimal Sold,
    decimal OutReturn, decimal Ending, decimal? Variance, decimal? Cost, decimal Value)
{
    /// <summary>What is really there at the end, going by the count; null when it was not counted.</summary>
    public decimal? Actual => Variance is { } v ? Ending + v : null;

    /// <summary>The stock at the end, as the Stock screen has it.</summary>
    public decimal OnHand => Ending + (Variance ?? 0);

    public bool IsOut => OnHand <= 0;

    /// <summary>In stock, but its value is unknown.</summary>
    public bool LacksCost => OnHand > 0 && Cost is null;

    public bool Moved => Added != 0 || Sold != 0 || OutReturn != 0 || Variance is not null;
}

public enum InventoryShow
{
    All = 0,
    Moved = 1,
    Counted = 2,
    Out = 3,
    NoCost = 4,
}

public sealed record InventoryValueReport(IReadOnlyList<InventoryValueRow> Rows)
{
    public decimal Value => Rows.Sum(r => r.Value);

    public int InStock => Rows.Count(r => !r.IsOut);

    public int Out => Rows.Count(r => r.IsOut);

    public int NoCost => Rows.Count(r => r.LacksCost);

    public int Counted => Rows.Count(r => r.Variance is not null);

    /// <summary>What the counts added or took off, at cost.</summary>
    public decimal VarianceValue => Rows.Sum(r => new Money((r.Variance ?? 0) * (r.Cost ?? 0)).Amount);

    public IReadOnlyList<InventoryValueRow> Only(InventoryShow show) => show switch
    {
        InventoryShow.Moved => [.. Rows.Where(r => r.Moved)],
        InventoryShow.Counted => [.. Rows.Where(r => r.Variance is not null)],
        InventoryShow.Out => [.. Rows.Where(r => r.IsOut)],
        InventoryShow.NoCost => [.. Rows.Where(r => r.LacksCost)],
        _ => Rows,
    };
}

/// <param name="ShowsCost">False when the user may not see costs: cost and value are then left out.</param>
public sealed record InventoryValueView(DateOnly From, DateOnly To, bool ShowsCost, InventoryValueReport Report);

/// <summary>
/// The Inventory value report (docs/SPRINT-52.md), worked out in one place for the counters and the owner portal. It starts from what is in stock now and
/// goes back through the stock changes, so the newest figures always agree with the Stock screen.
/// </summary>
public static class InventoryValue
{
    /// <summary>The columns of the table, grouped as on screen: system inventory, actual count, value.</summary>
    public static IReadOnlyList<string> Columns { get; } =
        ["Product", "SKU", "Unit", "Status", "Beginning", "Add", "Sold", "Out / return", "Ending", "Actual", "Variance"];

    public const string Note = "Ending = beginning + add - sold + out/return. Actual is the stock going by the counts of the period; variance is what they corrected. "
        + "Value is what was really in stock at the end, at its average cost then.";

    private static readonly HashSet<string> SoldTypes = [nameof(StockMovementType.Sale), nameof(StockMovementType.Ingredient)];

    private static readonly HashSet<string> AddedTypes =
    [
        nameof(StockMovementType.Opening), nameof(StockMovementType.Receipt), nameof(StockMovementType.TransferIn), nameof(StockMovementType.AdjustmentIn),
        nameof(StockMovementType.ConversionIn),
    ];

    /// <summary>Kinds of change that leave the average cost as it is.</summary>
    private static readonly HashSet<string> KeepsCost = [.. SoldTypes, nameof(StockMovementType.Return)];

    /// <summary>The places whose cost has changed since the end of the report; for the others today's average is also the one of then.</summary>
    public static IReadOnlyList<StockPlace> NeedCosts(IEnumerable<InventoryFlow> flows) =>
        flows.Where(f => f.After && !KeepsCost.Contains(f.Type)).Select(f => f.Place).Distinct().ToList();

    /// <summary>The average cost after these changes, by the rule every counter and the server use.</summary>
    public static IReadOnlyDictionary<StockPlace, decimal> CostsAfter(IEnumerable<InventoryCostStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var at = new Dictionary<StockPlace, (decimal OnHand, decimal Cost)>();
        foreach (var s in steps)
        {
            if (!Enum.TryParse<StockMovementType>(s.Type, out var type))
            {
                continue;
            }

            var (onHand, cost) = at.GetValueOrDefault(s.Place);
            at[s.Place] = (onHand + s.Quantity, StockBalance.AverageAfter(onHand, new Money(cost), s.Quantity, new Money(s.UnitCost), type, s.TakesBack).Amount);
        }

        return at.ToDictionary(x => x.Key, x => x.Value.Cost);
    }

    /// <param name="items">Every product that may show. One that is not listed any more shows only with stock or changes.</param>
    /// <param name="costs">The cost at the end for the places of <see cref="NeedCosts"/>.</param>
    /// <param name="counted">Products that were counted in the period, also when the count was the same as the stock.</param>
    public static InventoryValueReport Build(IReadOnlyList<InventoryItem> items, IEnumerable<InventoryBalance> balances, IEnumerable<InventoryFlow> flows,
        IReadOnlyDictionary<StockPlace, decimal> costs, IReadOnlySet<Guid> counted)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(costs);
        ArgumentNullException.ThrowIfNull(counted);
        var now = balances.ToDictionary(b => b.Place);
        var moves = flows.ToLookup(f => f.Place);
        var changed = NeedCosts(moves.SelectMany(m => m)).ToHashSet();
        var places = now.Keys.Concat(moves.Select(m => m.Key)).Distinct().ToLookup(p => p.ProductId);
        var rows = new List<InventoryValueRow>();
        foreach (var item in items)
        {
            decimal added = 0, sold = 0, other = 0, variance = 0, end = 0, value = 0, highest = 0;
            var wasCounted = counted.Contains(item.ProductId);
            var any = false;
            foreach (var place in places[item.ProductId])
            {
                var balance = now.GetValueOrDefault(place);
                var here = (balance?.OnHand ?? 0) - moves[place].Where(f => f.After).Sum(f => f.Quantity);
                foreach (var f in moves[place].Where(f => !f.After))
                {
                    any = true;
                    if (f.Type == nameof(StockMovementType.CountVariance))
                    {
                        variance += f.Quantity;
                        wasCounted |= f.Times > 0 || f.Quantity != 0;
                    }
                    else if (SoldTypes.Contains(f.Type))
                    {
                        sold -= f.Quantity;
                    }
                    else if (AddedTypes.Contains(f.Type))
                    {
                        added += f.Quantity;
                    }
                    else
                    {
                        other += f.Quantity; // also a kind this version does not know, so the line always adds up
                    }
                }

                var cost = changed.Contains(place) ? costs.GetValueOrDefault(place) : balance?.AverageCost ?? 0;
                end += here;
                value += new Money(here * cost).Amount;
                highest = Math.Max(highest, cost);
            }

            if (!item.Listed && !any && end == 0)
            {
                continue;
            }

            var ending = end - variance;
            var average = end > 0 && value > 0 ? new Money(value / end).Amount : highest;
            rows.Add(new InventoryValueRow(item.ProductId, item.Sku, item.Name, item.Category, item.Unit, ending - added + sold - other, added, sold, other, ending,
                wasCounted ? variance : null, average > 0 ? average : null, value));
        }

        return new InventoryValueReport([.. rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Sku, StringComparer.Ordinal)]);
    }
}
