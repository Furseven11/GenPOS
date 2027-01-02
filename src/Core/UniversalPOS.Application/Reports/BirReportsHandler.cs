using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Identity;
using static UniversalPOS.Application.Reports.ReportsHandler;

namespace UniversalPOS.Application.Reports;

/// <summary>
/// BIR backend reports (COMPLIANCE-PH §2) and the monthly sales export per terminal. Everything is read from the
/// records the sale, void, return and reading flows already wrote; nothing here changes data except the audit entry
/// for an export. Needs bir.reports.
/// </summary>
public sealed partial class BirReportsHandler(
    IAuthorizationService authorization,
    IReportQueries queries,
    ISaleRepository sales,
    IReadingRepository readings,
    ITerminalRegistrationRepository registrations,
    ITerminalTotalsRepository totals,
    IManualInvoiceRepository manuals,
    IDiscountBeneficiaryRepository beneficiaries,
    IDeviceRepository devices,
    ComplianceService compliance,
    ReadingBreakdownBuilder breakdown,
    CashSupport support,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IClock clock)
{
    public const string ReprintDocumentType = "REPRINT";

    public static IReadOnlyList<(BirReportKind Kind, string Title)> Options { get; } =
    [
        (BirReportKind.SalesSummary, "BIR sales summary (Annex E-1)"),
        (BirReportKind.SeniorBook, "Senior citizen sales book (Annex E-2)"),
        (BirReportKind.PwdBook, "PWD sales book (Annex E-3)"),
        (BirReportKind.AthleteBook, "National athletes and coaches sales book (Annex E-4)"),
        (BirReportKind.SoloParentBook, "Solo parent sales book (Annex E-5)"),
        (BirReportKind.ManualInvoices, "Replaced by handwritten invoices"),
        (BirReportKind.SalesSummaryByTax, "Sales summary by tax type"),
        (BirReportKind.SpecialDiscountsByType, "Special discounts by type (SC, PWD, ...)"),
        (BirReportKind.Voids, "Void report"),
        (BirReportKind.Returns, "Return and refund report"),
        (BirReportKind.Reprints, "Reprint report"),
    ];

    public async Task<ReportTable> RunAsync(BirReportKind kind, DateOnly from, DateOnly to, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.BirReports, approvalId, cancellationToken);
        var table = await RunCoreAsync(actor, kind, from, to, cancellationToken);
        if (IsBook(kind))
        {
            // The books show full ID numbers, so each look is in the audit trail.
            await AuditAsync(actor, "bir_report.viewed", new { kind = kind.ToString(), from, to, rows = table.Rows.Count }, cancellationToken);
        }

        return table;
    }

    private static bool IsBook(BirReportKind kind) =>
        kind is BirReportKind.SeniorBook or BirReportKind.PwdBook or BirReportKind.AthleteBook or BirReportKind.SoloParentBook;

    /// <summary>A backend report as CSV (bir.reports); the export is written to the audit trail.</summary>
    public async Task<ExportFile> ExportAsync(BirReportKind kind, DateOnly from, DateOnly to, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.BirReports, approvalId, cancellationToken);
        var table = await RunCoreAsync(actor, kind, from, to, cancellationToken);
        await AuditAsync(actor, "bir_report.exported", new { kind = kind.ToString(), from, to, rows = table.Rows.Count }, cancellationToken);
        return ToCsv(table, $"bir-{kind.ToString().ToLowerInvariant()}");
    }

    /// <summary>
    /// The terminal's month from its Z-readings: one row per day of the month (zero rows for days without a Z),
    /// beginning and ending series, grand totals and the tax breakdown.
    /// </summary>
    public async Task<ReportTable> MonthlyAsync(int year, int month, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.BirReports, approvalId, cancellationToken);
        return await MonthlyCoreAsync(actor, year, month, cancellationToken);
    }

    public async Task<ExportFile> MonthlyExportAsync(int year, int month, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.BirReports, approvalId, cancellationToken);
        var table = await MonthlyCoreAsync(actor, year, month, cancellationToken);
        await AuditAsync(actor, "monthly_sales.exported", new { year, month, rows = table.Rows.Count }, cancellationToken);
        var file = ToCsv(table, "monthly-sales");
        return file with { FileName = string.Create(CultureInfo.InvariantCulture, $"monthly-sales-{year:0000}-{month:00}.csv") };
    }

    private async Task<ReportTable> RunCoreAsync(Actor actor, BirReportKind kind, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from || to.DayNumber - from.DayNumber > 366)
        {
            throw new ValidationException("Choose a period of at most a year.");
        }

        var zone = await support.ZoneAsync(actor, ct);
        var f = StoreTime.Bounds(from, zone).From;
        var t = StoreTime.Bounds(to, zone).To;
        var title = Options.FirstOrDefault(o => o.Kind == kind).Title ?? throw new ValidationException("Unknown report.");
        var header = await HeaderAsync(actor, zone, ct);
        ReportTable Table(IReadOnlyList<string> cols, IEnumerable<IReadOnlyList<string>> rows, IReadOnlyList<string>? sumRow, string? note) =>
            new(title, from, to, cols, rows.ToList(), sumRow, note, header);

        switch (kind)
        {
            case BirReportKind.SalesSummary:
            {
                var (cols, rows, sumRow, note) = await SummaryAsync(actor, from, to, zone, ct);
                return Table(cols, rows, sumRow, note);
            }

            case BirReportKind.SeniorBook or BirReportKind.PwdBook or BirReportKind.AthleteBook or BirReportKind.SoloParentBook:
            {
                var (cols, rows, sumRow, note) = await BookAsync(actor, kind, f, t, zone, ct);
                return Table(cols, rows, sumRow, note);
            }

            case BirReportKind.ManualInvoices:
            {
                var list = await manuals.ListAsync(actor.DeviceId, f, t, ct);
                return Table(["Recorded", "Printed number", "Sale", "Handwritten number", "Handwritten date", "Amount", "VAT", "Reason"],
                    list.Select(m => Row(Local(m.OccurredAt, zone), m.OriginalNumber ?? "-", m.SaleNumber, m.ManualNumber, Day(m.ManualDate),
                        M(m.Amount.Amount), M(m.VatAmount.Amount), m.Reason)),
                    Row("Total", Count(list.Count), string.Empty, string.Empty, string.Empty, M(list.Sum(m => m.Amount.Amount)),
                        M(list.Sum(m => m.VatAmount.Amount)), string.Empty),
                    "These amounts are deducted in the BIR sales summary, because the handwritten booklet reports them.");
            }

            case BirReportKind.SalesSummaryByTax:
            {
                var days = Days(await queries.SalesByHourAsync(actor.BranchId, f, t, ct), zone, from, to);
                var returns = (await queries.ReturnsAsync(actor.BranchId, f, t, ct))
                    .GroupBy(r => StoreTime.Day(r.OccurredAt, zone)).ToDictionary(g => g.Key, g => (Total: g.Sum(r => r.Total), Vat: g.Sum(r => r.Vat)));
                var voids = (await queries.VoidsAsync(actor.BranchId, f, t, ct))
                    .GroupBy(v => StoreTime.Day(v.OccurredAt, zone)).ToDictionary(g => g.Key, g => g.Sum(v => v.Total));
                var rows = days.Where(d => d.Sales > 0 || returns.ContainsKey(d.Day) || voids.ContainsKey(d.Day)).ToList();
                decimal Ret(DateOnly d) => returns.GetValueOrDefault(d).Total;
                decimal Void(DateOnly d) => voids.GetValueOrDefault(d);
                return Table(
                    ["Day", "Sales", "Gross", "Regular discounts", "Special discounts", "VAT exemptions", "Vatable sales", "VAT", "VAT-exempt sales",
                        "Zero-rated sales", "Total sales", "Voids", "Returns", "Net of returns"],
                    rows.Select(d => Row(Day(d.Day), Count(d.Sales), M(d.Gross), M(d.RegularDiscounts), M(d.SpecialDiscounts),
                        M(d.Gross - d.RegularDiscounts - d.SpecialDiscounts - d.Total), M(d.VatableSales), M(d.Vat), M(d.VatExemptSales),
                        M(d.ZeroRatedSales), M(d.Total), M(Void(d.Day)), M(Ret(d.Day)), M(d.Total - Ret(d.Day)))),
                    Row("Total", Count(rows.Sum(d => d.Sales)), M(rows.Sum(d => d.Gross)), M(rows.Sum(d => d.RegularDiscounts)),
                        M(rows.Sum(d => d.SpecialDiscounts)), M(rows.Sum(d => d.Gross - d.RegularDiscounts - d.SpecialDiscounts - d.Total)),
                        M(rows.Sum(d => d.VatableSales)), M(rows.Sum(d => d.Vat)), M(rows.Sum(d => d.VatExemptSales)), M(rows.Sum(d => d.ZeroRatedSales)),
                        M(rows.Sum(d => d.Total)), M(rows.Sum(d => Void(d.Day))), M(rows.Sum(d => Ret(d.Day))), M(rows.Sum(d => d.Total - Ret(d.Day)))),
                    "Completed sales of this branch by store-local day. Voided sales are not in the totals and are shown separately.");
            }

            case BirReportKind.SpecialDiscountsByType:
            {
                var list = await sales.ListSpecialAsync(actor.BranchId, f, t, null, ct);
                var groups = list.GroupBy(s => s.SpecialDiscountType ?? "-").OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
                {
                    var gross = g.Sum(s => s.Lines.Where(l => l.SpecialKind is not null).Sum(l => l.Gross.Amount));
                    var net = g.Sum(s => s.Lines.Where(l => l.SpecialKind is not null).Sum(l => l.Net.Amount));
                    return (Type: g.Key, Count: g.Count(), Gross: gross, Discount: g.Sum(s => s.SpecialDiscounts.Amount),
                        Exemption: g.Sum(s => s.VatExemptions.Amount), Net: net);
                }).ToList();
                return Table(["Type", "Sales", "Gross (discounted items)", "Discount", "VAT exemption", "Net"],
                    groups.Select(x => Row(x.Type, Count(x.Count), M(x.Gross), M(x.Discount), M(x.Exemption), M(x.Net))),
                    Row("Total", Count(groups.Sum(x => x.Count)), M(groups.Sum(x => x.Gross)), M(groups.Sum(x => x.Discount)),
                        M(groups.Sum(x => x.Exemption)), M(groups.Sum(x => x.Net))),
                    "Per-sale details with the beneficiary are in the special-discount register (E-journal screen).");
            }

            case BirReportKind.Voids:
            {
                var list = await queries.VoidsAsync(actor.BranchId, f, t, ct);
                return Table(["Time", "Void number", "Sale", "Amount", "Reason", "By"],
                    list.OrderBy(v => v.OccurredAt).Select(v => Row(Local(v.OccurredAt, zone), v.SeriesNumber ?? v.Number, v.SaleSeriesNumber ?? v.SaleNumber,
                        M(v.Total), v.Reason, v.UserName)),
                    Row("Total", Count(list.Count), string.Empty, M(list.Sum(v => v.Total)), string.Empty, string.Empty), null);
            }

            case BirReportKind.Returns:
            {
                var list = await queries.ReturnsAsync(actor.BranchId, f, t, ct);
                return Table(["Time", "Return number", "Original sale", "Amount", "VAT", "Refund", "Reason", "By"],
                    list.OrderBy(r => r.OccurredAt).Select(r => Row(Local(r.OccurredAt, zone), r.SeriesNumber ?? r.Number,
                        r.OriginalSeriesNumber ?? r.SaleNumber, M(r.Total), M(r.Vat), r.RefundMethod, r.Reason, r.UserName)),
                    Row("Total", Count(list.Count), string.Empty, M(list.Sum(r => r.Total)), M(list.Sum(r => r.Vat)), string.Empty, string.Empty,
                        string.Empty), null);
            }

            case BirReportKind.Reprints:
            {
                var list = await queries.JournalDocumentsAsync(actor.DeviceId, ReprintDocumentType, f, t, ct);
                return Table(["Time", "Document", "By"],
                    list.OrderBy(r => r.OccurredAt).Select(r => Row(Local(r.OccurredAt, zone), r.DocumentNumber, r.UserName ?? string.Empty)),
                    Row("Total", Count(list.Count), string.Empty), "Reprints of this terminal, from the e-journal.");
            }

            default:
                throw new ValidationException("Unknown report.");
        }
    }

    private async Task<ReportTable> MonthlyCoreAsync(Actor actor, int year, int month, CancellationToken ct)
    {
        if (year is < 2000 or > 2100 || month is < 1 or > 12)
        {
            throw new ValidationException("Choose a valid month.");
        }

        var zone = await support.ZoneAsync(actor, ct);
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        if (first > StoreTime.Day(clock.UtcNow, zone))
        {
            throw new ValidationException("That month has not started yet.");
        }

        // A day's Z can be taken later than the day itself, so read until now and go by business date.
        var list = await readings.ListAsync(actor.DeviceId, StoreTime.Bounds(first, zone).From, clock.UtcNow.AddDays(1), ct);
        var zs = list.Where(r => r.Type == ReadingType.Z && r.BusinessDate >= first && r.BusinessDate <= last)
            .Select(r => (Reading: r, Totals: JsonSerializer.Deserialize<ReadingTotals>(r.TotalsJson, ShiftHandler.Json)!))
            .OrderBy(x => x.Reading.ZCounter ?? 0).ToList();
        var registration = await registrations.GetCurrentAsync(actor.DeviceId, clock.UtcNow, ct);
        var min = string.IsNullOrWhiteSpace(registration?.Min) ? "NOT REGISTERED" : registration!.Min;

        var rows = new List<IReadOnlyList<string>>();
        var sum = new decimal[11];
        for (var d = first; d <= last; d = d.AddDays(1))
        {
            var day = zs.Where(x => x.Reading.BusinessDate == d).ToList();
            var t = day.Select(x => x.Totals).ToList();
            var values = new[]
            {
                t.Sum(x => x.Gross), t.Sum(x => x.RegularDiscounts), t.Sum(x => x.SpecialDiscounts), t.Sum(x => x.VatExemptions),
                t.Sum(x => x.VatableSales), t.Sum(x => x.Vat), t.Sum(x => x.VatExemptSales), t.Sum(x => x.ZeroRatedSales),
                t.Sum(x => x.Voids), t.Sum(x => x.Returns), t.Sum(x => x.Net),
            };
            for (var i = 0; i < values.Length; i++)
            {
                sum[i] += values[i];
            }

            var withSales = t.Where(x => x.FirstSale is not null).ToList();
            var cells = new List<string>
            {
                min, Day(d),
                day.Count == 0 ? string.Empty : string.Join(" ", day.Select(x => Count((int)(x.Reading.ZCounter ?? 0)))),
                withSales.FirstOrDefault()?.FirstSale ?? string.Empty,
                withSales.LastOrDefault()?.LastSale ?? string.Empty,
                day.Count == 0 ? string.Empty : M(day[0].Reading.PreviousGrandTotal.Amount),
                day.Count == 0 ? string.Empty : M(day[^1].Reading.PresentGrandTotal.Amount),
                Count(t.Sum(x => x.SalesCount)),
            };
            cells.AddRange(values.Select(v => M(v)));
            rows.Add(cells);
        }

        var sums = new List<string>
        {
            min, "Total", Count(zs.Count), string.Empty, string.Empty,
            zs.Count == 0 ? string.Empty : M(zs[0].Reading.PreviousGrandTotal.Amount),
            zs.Count == 0 ? string.Empty : M(zs[^1].Reading.PresentGrandTotal.Amount),
            Count(zs.Sum(x => x.Totals.SalesCount)),
        };
        sums.AddRange(sum.Select(v => M(v)));
        return new ReportTable(string.Create(CultureInfo.InvariantCulture, $"Monthly sales {year:0000}-{month:00}"), first, last,
            ["MIN", "Day", "Z counter", "Beginning number", "Ending number", "Beginning grand total", "Ending grand total", "Sales", "Gross",
                "Regular discounts", "Special discounts", "VAT exemptions", "Vatable sales", "VAT", "VAT-exempt sales", "Zero-rated sales", "Voids",
                "Returns", "Net sales"],
            rows, sums,
            zs.Count == 0
                ? "No Z-reading in this month: every day is zero."
                : "From this terminal's Z-readings. Days without a Z-reading are zero; a day's sales count once its Z-reading is taken.");
    }

    private Task AuditAsync(Actor actor, string action, object details, CancellationToken ct) =>
        unitOfWork.ExecuteAsync(c => auditLog.AppendAsync(new AuditEntry(action, "report", actor.DeviceId, actor.TenantId, actor.BranchId,
            actor.DeviceId, actor.UserId, null, AuditJson.Of(new { details, approvedBy = actor.ApprovedBy })), c), ct);
}
