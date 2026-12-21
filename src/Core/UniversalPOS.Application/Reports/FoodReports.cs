using System.Text.Json;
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
    CashSupport support)
{
    internal const string SalesNote = "Completed food sales; voided sales are not counted and returns are not deducted.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static bool IsFood(ReportKind kind) => kind is >= ReportKind.FoodByOrderType and <= ReportKind.FoodSoldOut;

    internal async Task<FoodTable> RunAsync(ReportKind kind, Actor actor, TimeZoneInfo zone, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        switch (kind)
        {
            case ReportKind.FoodByOrderType:
            {
                var sales = await queries.FoodSalesAsync(actor.BranchId, from, to, ct);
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
                var sales = (await queries.FoodSalesAsync(actor.BranchId, from, to, ct)).Where(s => s.OrderType == nameof(Domain.Sales.OrderType.Delivery)).ToList();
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
                var sales = await queries.FoodSalesAsync(actor.BranchId, from, to, ct);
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
                var sales = await queries.FoodSalesAsync(actor.BranchId, from, to, ct);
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

                var sold = (await queries.SalesByProductAsync(actor.BranchId, from, to, ct))
                    .Where(r => Guid.TryParse(r.Key, out var id) && !skip.Contains(id))
                    .ToList();
                var soldIds = sold.Select(r => Guid.Parse(r.Key)).ToHashSet();
                var menu = await products.SearchAsync(new ProductSearch(actor.TenantId, null, null, false, FoodHandler.MaxMenuItems, ProductType.Menu), ct);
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
                var sales = (await queries.FoodSalesAsync(actor.BranchId, from, to, ct)).Where(s => s.ServiceCharge != 0).ToList();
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

            default:
                throw new ValidationException("Unknown report.");
        }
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
