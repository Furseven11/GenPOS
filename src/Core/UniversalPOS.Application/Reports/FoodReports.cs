using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using static UniversalPOS.Application.Reports.ReportsHandler;

namespace UniversalPOS.Application.Reports;

/// <summary>A report's table before the handler adds its title and period.</summary>
internal sealed record FoodTable(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<string>? Totals, string? Note);

/// <summary>
/// Food service reports (Sprint 08e Step 4): sales by order type, delivery channel (with commissions), server and hour, best
/// and slowest dishes, service charge to distribute, kitchen cancels and sold-out times. Completed sales only; returns are not
/// deducted (they are in Voids and returns).
/// </summary>
public sealed class FoodReports(
    IReportQueries queries,
    IFoodSettingsRepository foodSettings,
    IKitchenTicketRepository tickets,
    IOpenOrderRepository orders,
    IMenuAvailabilityRepository availability,
    IProductRepository products,
    IUnitRepository units,
    RecipeHandler recipes,
    IClock clock,
    CashSupport support)
{
    internal const string SalesNote = "Completed food sales; voided sales are not counted and returns are not deducted.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static bool IsFood(ReportKind kind) => kind is >= ReportKind.FoodByOrderType and <= ReportKind.FoodCost;

    internal async Task<FoodTable> RunAsync(ReportKind kind, Actor actor, TimeZoneInfo zone, DateTimeOffset from, DateTimeOffset to, bool costs,
        AreaFilter? area, CancellationToken ct)
    {
        switch (kind)
        {
            case ReportKind.FoodByOrderType:
            {
                var sales = await SalesAsync(actor, from, to, area, ct);
                var rows = sales.GroupBy(s => s.OrderType)
                    .OrderBy(g => TypeOrder(g.Key))
                    .Select(g => Row(TypeName(g.Key), Count(g.Count()), Count(g.Sum(s => s.GuestCount)), M(g.Sum(s => s.Total)), Avg(g.Sum(s => s.Total), g.Count()),
                        Avg(g.Sum(s => s.Total), g.Sum(s => s.GuestCount)), M(g.Sum(s => s.ServiceCharge))))
                    .ToList();
                return new FoodTable(["Order type", "Bills", "Guests", "Amount", "Average bill", "Per guest", "Service charge"], rows,
                    Row("Total", Count(sales.Count), Count(sales.Sum(s => s.GuestCount)), M(sales.Sum(s => s.Total)), Avg(sales.Sum(s => s.Total), sales.Count),
                        Avg(sales.Sum(s => s.Total), sales.Sum(s => s.GuestCount)), M(sales.Sum(s => s.ServiceCharge))),
                    SalesNote + " Guests come from open orders (counted on the first bill of a split order).");
            }

            case ReportKind.FoodByChannel:
            {
                var sales = (await SalesAsync(actor, from, to, area, ct)).Where(s => s.OrderType == nameof(Domain.Sales.OrderType.Delivery)).ToList();
                var rows = sales.GroupBy(s => s.ChannelId)
                    .Select(g => (Name: g.Key is null ? "Delivery, no channel" : g.OrderByDescending(s => s.OccurredAt).First().ChannelName ?? "?",
                        Bills: g.Count(), Amount: g.Sum(s => s.Total), Commission: g.Sum(s => s.Commission)))
                    .OrderByDescending(r => r.Amount)
                    .Select(r => Row(r.Name, Count(r.Bills), M(r.Amount), M(r.Commission), M(r.Amount - r.Commission), Avg(r.Amount, r.Bills)))
                    .ToList();
                var amount = sales.Sum(s => s.Total);
                var commission = sales.Sum(s => s.Commission);
                return new FoodTable(["Channel", "Orders", "Amount", "Commission", "After commission", "Average order"], rows,
                    Row("Total", Count(sales.Count), M(amount), M(commission), M(amount - commission), Avg(amount, sales.Count)),
                    SalesNote + " Commission uses the channel's % at the time of each sale; check it against the app's own statement.");
            }

            case ReportKind.FoodByServer:
            {
                var sales = await SalesAsync(actor, from, to, area, ct);
                var rows = sales.GroupBy(s => s.ServerUserId)
                    .Select(g => (Name: g.First().ServerName, Bills: g.Count(), Guests: g.Sum(s => s.GuestCount), Amount: g.Sum(s => s.Total),
                        Service: g.Sum(s => s.ServiceCharge)))
                    .OrderByDescending(r => r.Amount)
                    .Select(r => Row(r.Name, Count(r.Bills), Count(r.Guests), M(r.Amount), Avg(r.Amount, r.Bills), M(r.Service)))
                    .ToList();
                return new FoodTable(["Server", "Bills", "Guests", "Amount", "Average bill", "Service charge"], rows,
                    Row("Total", Count(sales.Count), Count(sales.Sum(s => s.GuestCount)), M(sales.Sum(s => s.Total)), Avg(sales.Sum(s => s.Total), sales.Count),
                        M(sales.Sum(s => s.ServiceCharge))),
                    SalesNote + " The server is who opened the order; a sale rung up straight at the till counts for its cashier.");
            }

            case ReportKind.FoodByHour:
            {
                var sales = await SalesAsync(actor, from, to, area, ct);
                var rows = sales.GroupBy(s => StoreTime.ToLocal(s.OccurredAt, zone).Hour)
                    .OrderBy(g => g.Key)
                    .Select(g => Row($"{g.Key:00}:00-{g.Key:00}:59", Count(g.Count()), Count(g.Sum(s => s.GuestCount)), M(g.Sum(s => s.Total)),
                        Avg(g.Sum(s => s.Total), g.Count())))
                    .ToList();
                return new FoodTable(["Hour", "Bills", "Guests", "Amount", "Average bill"], rows,
                    Row("Total", Count(sales.Count), Count(sales.Sum(s => s.GuestCount)), M(sales.Sum(s => s.Total)), Avg(sales.Sum(s => s.Total), sales.Count)),
                    SalesNote + " Every day of the period is added up by the hour of the day.");
            }

            case ReportKind.FoodDishes:
            {
                var food = await foodSettings.GetAsync(actor.TenantId, ct);
                var skip = new HashSet<Guid>();
                if (food.ServiceChargeProductId is { } sc)
                {
                    skip.Add(sc);
                }

                if (food.ContainerProductId is { } container)
                {
                    skip.Add(container);
                }

                var sold = (await queries.SalesByProductAsync(actor.BranchId, from, to, ct, area))
                    .Where(r => Guid.TryParse(r.Key, out var id) && !skip.Contains(id))
                    .ToList();
                var soldIds = sold.Select(r => Guid.Parse(r.Key)).ToHashSet();
                var menu = await products.SearchAsync(new ProductSearch(actor.TenantId, null, null, false, FoodHandler.MaxMenuItems, ProductType.Menu, Area: area, Branch: actor.BranchId), ct);
                var unsold = menu.Where(p => p.IsActive && !soldIds.Contains(p.Id) && !skip.Contains(p.Id)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase);
                var rank = 0;
                var rows = sold.OrderByDescending(r => r.Quantity).ThenByDescending(r => r.Net)
                    .Select(r => Row(Count(++rank), r.Name, Q(r.Quantity), Count(r.Sales), M(r.Net)))
                    .Concat(unsold.Select(p => Row("-", p.Name, "0", "0", M(0))))
                    .ToList();
                return new FoodTable(["Rank", "Dish", "Quantity", "Bills", "Amount"], rows, Row("Total", string.Empty, Q(sold.Sum(r => r.Quantity)),
                        string.Empty, M(sold.Sum(r => r.Net))),
                    "Best sellers first, slowest last; menu items with no sale at the bottom. Quantities are in each item's base unit; returns are "
                    + "deducted. The service charge and container charge are left out.");
            }

            case ReportKind.FoodServiceCharge:
            {
                var sales = (await SalesAsync(actor, from, to, area, ct)).Where(s => s.ServiceCharge != 0).ToList();
                var rows = sales.GroupBy(s => StoreTime.Day(s.OccurredAt, zone))
                    .OrderBy(g => g.Key)
                    .Select(g => Row(Day(g.Key), Count(g.Count()), M(g.Sum(s => s.Total)), M(g.Sum(s => s.ServiceCharge))))
                    .ToList();
                return new FoodTable(["Day", "Bills with service charge", "Amount", "Service charge"], rows,
                    Row("Total", Count(sales.Count), M(sales.Sum(s => s.Total)), M(sales.Sum(s => s.ServiceCharge))),
                    "Service charge to distribute. Under RA 11360 all service charges collected go to the covered (non-managerial) employees in equal "
                    + "shares, at least every two weeks. Confirm the rules with your accountant. Returns are not deducted.");
            }

            case ReportKind.FoodKitchenCancels:
            {
                var list = await tickets.ListCancelsAsync(actor.BranchId, from, to, ct);
                var labels = await orders.OrderLabelsAsync(list.Select(t => t.OrderId).Distinct().ToList(), ct);
                var names = await support.NamesAsync(list.Select(t => t.UserId).Concat(list.Where(t => t.ApprovedBy is not null).Select(t => t.ApprovedBy!.Value)), ct);
                var rows = new List<IReadOnlyList<string>>();
                decimal items = 0;
                foreach (var t in list)
                {
                    var lines = JsonSerializer.Deserialize<List<KitchenTicketLine>>(t.LinesJson, Json) ?? [];
                    items += lines.Where(l => l.ForItem is null).Sum(l => l.Quantity);
                    rows.Add(Row(Local(t.CreatedAt, zone), labels.GetValueOrDefault(t.OrderId, "?"), t.StationName,
                        string.Join(", ", lines.Select(l => $"{Q(l.Quantity)} {l.Name}")), t.Reason ?? string.Empty, names.GetValueOrDefault(t.UserId, "?"),
                        t.ApprovedBy is { } a ? names.GetValueOrDefault(a, "?") : string.Empty));
                }

                return new FoodTable(["Time", "Order", "Station", "Items", "Reason", "By", "Approved by"], rows,
                    Row("Total", Count(list.Count) + " tickets", string.Empty, Q(items) + " items", string.Empty, string.Empty, string.Empty),
                    "Items cancelled after they were sent to the kitchen (CANCEL tickets). Unsent items removed from an order are not listed.");
            }

            case ReportKind.FoodSoldOut:
            {
                var changes = await availability.ListChangesAsync(actor.BranchId, from, to, ct);
                var items = (await products.ListByIdsAsync(changes.Select(c => c.ProductId).Distinct().ToList(), ct)).ToDictionary(p => p.Id, p => p.Name);
                var names = await support.NamesAsync(changes.Where(c => c.ChangedBy is not null).Select(c => c.ChangedBy!.Value), ct);
                var rows = new List<IReadOnlyList<string>>();
                foreach (var g in changes.GroupBy(c => c.ProductId))
                {
                    var ordered = g.OrderBy(c => c.ChangedAt).ToList();
                    for (var i = 0; i < ordered.Count; i++)
                    {
                        if (ordered[i].Available)
                        {
                            continue;
                        }

                        var back = ordered.Skip(i + 1).FirstOrDefault(c => c.Available);
                        rows.Add(Row(items.GetValueOrDefault(g.Key, "?"), Local(ordered[i].ChangedAt, zone), back is null ? "Still sold out" : Local(back.ChangedAt, zone),
                            ordered[i].ChangedBy is { } by ? names.GetValueOrDefault(by, "?") : string.Empty));
                    }
                }

                rows = rows.OrderBy(r => r[1], StringComparer.Ordinal).ToList();
                return new FoodTable(["Dish", "Sold out at", "Available again", "Ticked by"], rows, Row("Total", Count(rows.Count) + " times", string.Empty, string.Empty),
                    "From the Today's menu ticks in the period (kept from version 0.20.0 on).");
            }

            case ReportKind.FastLateOrders:
            {
                var now = clock.UtcNow;
                var list = (await orders.ListFastForBranchAsync(actor.BranchId, from, to, ct)).Where(o => o.KitchenStatus != KitchenStatus.Stopped).ToList();
                static int Minutes(OpenOrder o, DateTimeOffset now) => (int)((o.ReadyAt ?? now) - o.OpenedAt).TotalMinutes;
                var late = list.Where(o => o.IsLate(now)).ToList();
                var done = list.Where(o => o.ReadyAt is not null).ToList();
                var rows = late.OrderByDescending(o => Minutes(o, now))
                    .Select(o => Row(Local(o.OpenedAt, zone), o.Label, TypeName(o.OrderType.ToString()), Count(Minutes(o, now)), Count(o.LateMinutes),
                        o.ReadyAt is null ? "Never marked ready" : Local(o.ReadyAt.Value, zone)))
                    .ToList();
                var average = done.Count == 0 ? "-" : Q(decimal.Round((decimal)done.Average(o => (o.ReadyAt!.Value - o.OpenedAt).TotalMinutes), 1));
                return new FoodTable(["Ordered", "Order", "Type", "Minutes", "Late after", "Ready at"], rows,
                    Row("Total", $"{late.Count} late of {list.Count}", string.Empty, string.Empty, string.Empty, string.Empty),
                    $"Slowest first. Average time to get ready: {average} minutes. An order counts as ready when it is marked on the Ready list.");
            }

            case ReportKind.FastSizes:
            {
                var sold = await queries.FastSizesAsync(actor.BranchId, from, to, ct);
                var rank = 0;
                return new FoodTable(["Rank", "Item and size", "Quantity", "Orders", "Amount"],
                    sold.OrderByDescending(r => r.Quantity).ThenByDescending(r => r.Net)
                        .Select(r => Row(Count(++rank), r.Name, Q(r.Quantity), Count(r.Sales), M(r.Net))).ToList(),
                    Row("Total", string.Empty, Q(sold.Sum(r => r.Quantity)), string.Empty, M(sold.Sum(r => r.Net))),
                    "Fast food and café orders only. Items inside a meal are counted at their price in the meal. Voided sales are not counted; returns are not deducted.");
            }

            case ReportKind.FastMeals:
            {
                var sold = await queries.FastMealsAsync(actor.BranchId, from, to, ct);
                return new FoodTable(["Meal", "Item", "Meals", "Orders", "Amount"],
                    sold.OrderByDescending(r => r.Quantity).ThenByDescending(r => r.Net)
                        .Select(r => Row(r.MealName, r.ItemName, Q(r.Quantity), Count(r.Sales), M(r.Net))).ToList(),
                    Row("Total", string.Empty, Q(sold.Sum(r => r.Quantity)), string.Empty, M(sold.Sum(r => r.Net))),
                    "The amount is the item with its side, drink and extras. Voided sales are not counted; returns are not deducted.");
            }

            case ReportKind.IngredientsUsed:
            {
                var used = (await queries.MovementsAsync(actor.BranchId, from, to, ct))
                    .Where(m => m.Type == nameof(Domain.Inventory.StockMovementType.Ingredient) && m.Quantity != 0).OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                var codes = (await units.ListAsync(actor.TenantId, ct)).ToDictionary(u => u.Id, u => u.Label);
                var unitOf = (await products.ListByIdsAsync(used.Select(m => m.ProductId).Distinct().ToList(), ct))
                    .ToDictionary(p => p.Id, p => codes.GetValueOrDefault(p.BaseUnitId) ?? string.Empty);
                string[] columns = costs ? ["SKU", "Ingredient", "Used", "Unit", "Cost"] : ["SKU", "Ingredient", "Used", "Unit"];
                return new FoodTable(columns,
                    used.Select(m => costs ? Row(m.Sku, m.Name, Q(-m.Quantity), unitOf.GetValueOrDefault(m.ProductId, string.Empty), M(-m.Cost))
                        : Row(m.Sku, m.Name, Q(-m.Quantity), unitOf.GetValueOrDefault(m.ProductId, string.Empty))).ToList(),
                    costs ? Row("Total", string.Empty, string.Empty, string.Empty, M(-used.Sum(m => m.Cost))) : null,
                    "What the recipes took out of the stock on paid sales; voided sales are put back. Compare it with a stock count to find waste.");
            }

            case ReportKind.FoodCost:
            {
                var items = (await recipes.RowsAsync(actor, null, true, ct)).Where(r => r is { Ingredients: > 0, Price: not null }).ToList();
                return new FoodTable(["Item", "Size", "Price", "Ingredients cost", "Cost %", "Left per serving"],
                    items.OrderByDescending(r => r.CostPercent ?? 0)
                        .Select(r => Row(r.Name, r.SizeName ?? string.Empty, M(r.Price!.Value), M(r.Cost ?? 0), Q(r.CostPercent ?? 0), M(r.Price.Value - (r.Cost ?? 0))))
                        .ToList(), null,
                    "Today's prices (VAT included) and the ingredients' average cost now, highest cost first. Items without a recipe are left out; labour, gas and rent are not in it.");
            }

            default:
                throw new ValidationException("Unknown report.");
        }
    }

    /// <summary>Carinderia bills or fast orders alone when one of them was asked for.</summary>
    private async Task<IReadOnlyList<FoodSaleRow>> SalesAsync(Actor actor, DateTimeOffset from, DateTimeOffset to, AreaFilter? area, CancellationToken ct)
    {
        var sales = await queries.FoodSalesAsync(actor.BranchId, from, to, ct);
        return area is null ? sales : sales.Where(s => s.Fast == (area.Show == BusinessArea.FastFood)).ToList();
    }

    private static int TypeOrder(string type) => type switch
    {
        "DineIn" => 1,
        "TakeOut" => 2,
        "Delivery" => 3,
        _ => 4,
    };

    private static string TypeName(string type) => type switch
    {
        "DineIn" => "Dine-in",
        "TakeOut" => "Take-out",
        "Delivery" => "Delivery",
        _ => type,
    };

    private static string Avg(decimal amount, int count) => count == 0 ? string.Empty : M(decimal.Round(amount / count, 2, MidpointRounding.AwayFromZero));
}
