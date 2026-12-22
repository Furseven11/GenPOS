using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;
using static UniversalPOS.Application.Reports.ReportsHandler;

namespace UniversalPOS.Application.Reports;

/// <summary>Computers and gadgets reports (docs/SPRINT-14.md §7), from the store's own records.</summary>
public sealed class GadgetReports(IReportQueries queries, IGadgetRepository gadgets, ISerialRepository serials, SerialHandler serialHandler, GadgetSupport support)
{
    internal static bool IsGadget(ReportKind kind) => kind is >= ReportKind.SalesBySalesperson and <= ReportKind.LendersOwe;

    internal async Task<FoodTable> RunAsync(ReportKind kind, Actor actor, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var place = await support.PlaceAsync(actor, ct);
        string Local(DateTimeOffset at) => WarrantyDates.Day(StoreDay(place, at));
        switch (kind)
        {
            case ReportKind.SalesBySalesperson:
            {
                var rows = await queries.SalesBySalespersonAsync(actor.BranchId, from, to, ct);
                return new FoodTable(["Salesperson", "Sales", "Units", "Amount"],
                    rows.Select(r => Row(r.Name, Count(r.Sales), Q(r.Quantity), M(r.Net))).ToList(),
                    Row("Total", string.Empty, Q(rows.Sum(r => r.Quantity)), M(rows.Sum(r => r.Net))),
                    "Items with a salesperson on completed sales; voided sales are not counted and returned items are taken off.");
            }

            case ReportKind.OpenClaims:
            {
                var jobs = (await gadgets.ListJobsAsync(actor.BranchId, null, openOnly: true, 500, ct)).Where(j => j.IsOpen).OrderBy(j => j.OpenedAt).ToList();
                return new FoodTable(["Job", "Kind", "Received", "Days", "Customer", "Item", "Serial", "Status"],
                    jobs.Select(j => Row(j.Number, j.Kind == JobKind.Claim ? "Claim" : "Repair", Local(j.OpenedAt), Count(j.AgeInDays(place.Now)), j.CustomerName,
                        j.ItemName, Serial(j.Serial), JobOrder.StatusName(j.Status))).ToList(),
                    null, $"A warranty repair should be finished within {JobOrder.RepairDays} days.");
            }

            case ReportKind.UnitsAtSuppliers:
            {
                var jobs = (await gadgets.ListJobsAsync(actor.BranchId, null, openOnly: true, 500, ct)).Where(j => j.SentTo is not null)
                    .Select(j => (Job: j, Sent: j.Entries.Where(e => e.Type == JobEntryType.SentToSupplier).Max(e => e.OccurredAt))).OrderBy(x => x.Sent).ToList();
                return new FoodTable(["Supplier", "Sent", "Days", "Job", "Item", "Serial", "Owner"],
                    jobs.Select(x => Row(x.Job.SentTo!, Local(x.Sent), Count(Days(place, x.Sent)), x.Job.Number, x.Job.ItemName, Serial(x.Job.Serial),
                        x.Job.UnitOpen ? "Store (customer was given another unit)" : x.Job.CustomerName)).ToList(), null, null);
            }

            case ReportKind.UnclaimedItems:
            {
                var jobs = (await gadgets.ListJobsAsync(actor.BranchId, null, openOnly: true, 500, ct)).Where(j => j.Status == JobStatus.Ready)
                    .Select(j => (Job: j, Ready: j.Entries.Where(e => e.Type is JobEntryType.Ready or JobEntryType.BillVoided).Max(e => e.OccurredAt)))
                    .OrderBy(x => x.Ready).ToList();
                var late = (await gadgets.ListReservationsAsync(actor.BranchId, null, openOnly: true, 500, ct)).Where(r => r.Date < place.Today).OrderBy(r => r.Date)
                    .ToList();
                return new FoodTable(["What", "Number", "Since", "Days", "Customer", "Phone", "Item", "To pay"],
                    jobs.Select(x => Row("Repair or claim ready", x.Job.Number, Local(x.Ready), Count(Days(place, x.Ready)), x.Job.CustomerName, x.Job.Phone ?? string.Empty,
                            x.Job.ItemName, M(x.Job.Total)))
                        .Concat(late.Select(r => Row(r.IsPreOrder ? "Pre-order past its date" : "Reservation past its date", r.Number, WarrantyDates.Day(r.Date),
                            Count(place.Today.DayNumber - r.Date.DayNumber), r.CustomerName, r.Phone ?? string.Empty, string.Join(", ", r.Lines.Select(l => l.Name)),
                            M(r.ToPay)))).ToList(), null, null);
            }

            case ReportKind.SerialsNotMatching:
            {
                var gaps = await serialHandler.GapsAsync(actor, ct);
                var check = await serials.ListAsync(new SerialQuery(actor.BranchId, ToCheck: true, Take: 500), ct);
                return new FoodTable(["What", "SKU", "Product", "Serial", "In stock", "With serial"],
                    gaps.Select(g => Row(g.OnHand > g.WithSerial ? "Units without a serial" : "More serials than stock", g.Sku, g.Name, string.Empty, Q(g.OnHand),
                            Count(g.WithSerial)))
                        .Concat(check.Select(u => Row(u.SoldTwice ? "Sold twice" : "Sold without being scanned in", u.Sku, u.ProductName, u.UnitSerial.Display,
                            string.Empty, string.Empty))).ToList(), null,
                    "Add missing serials in Serial numbers. Stock itself is corrected with a count or an adjustment.");
            }

            default:
            {
                var owed = (await gadgets.ListInstallmentsAsync(actor.BranchId, owedOnly: true, 1000, ct)).Where(i => i.Balance > Money.Zero)
                    .OrderBy(i => i.Lender, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.SoldAt).ToList();
                return new FoodTable(["Bank or lender", "Sale", "Date", "Days", "Customer", "Months", "Approval", "Amount", "Still owed"],
                    owed.Select(i => Row(i.Lender, i.SaleNumber, Local(i.SoldAt), Count(Days(place, i.SoldAt)), i.CustomerName ?? string.Empty, Count(i.Months),
                        i.ApprovalCode, M(i.Amount.Amount), M(i.Balance.Amount))).ToList(),
                    Row("Total", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, M(owed.Sum(i => i.Amount.Amount)),
                        M(owed.Sum(i => i.Balance.Amount))), null);
            }
        }
    }

    private static DateOnly StoreDay(StorePlace place, DateTimeOffset at) => DateOnly.FromDateTime(place.Local(at).DateTime);

    private static int Days(StorePlace place, DateTimeOffset since) => Math.Max(0, (int)(place.Now - since).TotalDays);

    private static string Serial(string? text) => text is null ? string.Empty : GadgetSales.Split(text).Display;
}
