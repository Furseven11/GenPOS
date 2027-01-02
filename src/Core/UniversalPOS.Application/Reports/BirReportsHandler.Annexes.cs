using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Sales;
using static UniversalPOS.Application.Reports.ReportsHandler;

namespace UniversalPOS.Application.Reports;

/// <summary>The reports in the form of RMO 24-2023: sales summary (Annex E-1) and the discount books (E-2 to E-5).</summary>
public sealed partial class BirReportsHandler
{
    private sealed record Body(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<string>? Totals, string? Note);

    /// <summary>Seller, TIN, software and version, serial number, MIN, terminal, time and user: the head of every BIR report.</summary>
    private async Task<IReadOnlyList<string>> HeaderAsync(Actor actor, TimeZoneInfo zone, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var head = await support.HeaderAsync(actor, now, ct);
        var reg = head.Registered ? head.Registration : null;
        var device = await devices.GetAsync(actor.DeviceId, ct);
        return
        [
            reg?.SellerName ?? head.BusinessName,
            reg?.SellerAddress ?? head.Address ?? head.StoreName,
            reg is null ? "TIN NOT REGISTERED" : (reg.VatRegistered ? "VAT REG TIN " : "NON-VAT REG TIN ") + reg.Tin,
            $"{ReceiptBuilder.SoftwareLines[0]} {device?.AppVersion}".TrimEnd(),
            "Serial No. " + (reg?.SerialNumber ?? "NOT REGISTERED"),
            "MIN " + (reg?.Min ?? "NOT REGISTERED"),
            "POS terminal " + (device?.DeviceName ?? "-"),
            "Generated " + StoreTime.ToLocal(now, zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            "User " + await support.NameAsync(actor.UserId, ct),
        ];
    }

    /// <summary>Annex E-1: one row per Z-reading, with the day's handwritten replacements deducted.</summary>
    private async Task<Body> SummaryAsync(Actor actor, DateOnly from, DateOnly to, TimeZoneInfo zone, CancellationToken ct)
    {
        string[] columns =
        [
            "Date", "Beginning SI No.", "Ending SI No.", "Grand accumulated sales, ending", "Grand accumulated sales, beginning",
            "Sales issued with manual SI (RR 16-2018)", "Gross sales for the day", "VATable sales", "VAT amount", "VAT-exempt sales", "Zero-rated sales",
            "Discount SC", "Discount PWD", "Discount NAAC", "Discount solo parent", "Other discounts", "Returns", "Voids", "Total deductions",
            "VAT adj. SC", "VAT adj. PWD", "VAT adj. other discounts", "VAT on returns", "VAT on voids", "Total VAT adjustment", "VAT payable",
            "Net sales", "Sales overrun/overflow", "Total income", "Reset counter", "Z-counter", "Remarks",
        ];

        // A day's Z can be taken on a later day, so read until now and go by business date.
        var zs = (await readings.ListAsync(actor.DeviceId, StoreTime.Bounds(from, zone).From, clock.UtcNow.AddDays(1), ct))
            .Where(r => r.Type == ReadingType.Z && r.BusinessDate >= from && r.BusinessDate <= to)
            .OrderBy(r => r.ZCounter ?? 0).ToList();
        var entries = zs.Count == 0 ? [] : await totals.ListEntriesAsync(actor.DeviceId, zs[0].FromSequence - 1, ct);
        var manual = (await manuals.ListAsync(actor.DeviceId, StoreTime.Bounds(from, zone).From, StoreTime.Bounds(to, zone).To, ct))
            .GroupBy(m => StoreTime.Day(m.OccurredAt, zone)).ToDictionary(g => g.Key, g => (Total: g.Sum(m => m.Amount.Amount), Vat: g.Sum(m => m.VatAmount.Amount)));
        var rows = new List<IReadOnlyList<string>>();
        var sums = new decimal[columns.Length];

        void Add(string day, string first, string last, string ending, string beginning, IReadOnlyList<decimal> amounts, string zCounter, string remarks)
        {
            var row = new List<string> { day, first, last, ending, beginning };
            row.AddRange(amounts.Select(a => M(a)));
            row.AddRange(["0", zCounter, remarks]);
            rows.Add(row);
            for (var i = 0; i < amounts.Count; i++)
            {
                sums[5 + i] += amounts[i];
            }
        }

        foreach (var z in zs)
        {
            var t = JsonSerializer.Deserialize<ReadingTotals>(z.TotalsJson, ShiftHandler.Json)!;
            var covered = entries.Where(e => e.Sequence >= z.FromSequence && e.Sequence <= z.ToSequence).ToList();
            var b = t.Bir ?? await breakdown.ForEntriesAsync(actor.TenantId, covered, ct);
            manual.Remove(z.BusinessDate, out var replaced);
            var back = await ReturnsOnReplacedAsync(covered, ct);
            replaced = (replaced.Total - back.Total, replaced.Vat - back.Vat);
            SpecialTotal? Of(string code) => b.Specials.FirstOrDefault(s => s.Code == code);
            var (sc, pwd, naac, solo) = (Of("SC"), Of("PWD"), Of("NAAC"), Of("SOLO"));
            var known = (sc?.Discount ?? 0) + (pwd?.Discount ?? 0) + (naac?.Discount ?? 0) + (solo?.Discount ?? 0);
            var others = t.RegularDiscounts + t.SpecialDiscounts - known;
            var deductions = known + others + t.Returns + t.Voids;
            var otherVat = t.VatExemptions - (sc?.VatExemption ?? 0) - (pwd?.VatExemption ?? 0);
            var net = t.Net - t.Voids - t.Returns - replaced.Total;
            Add(Day(z.BusinessDate), t.FirstSale ?? string.Empty, t.LastSale ?? string.Empty, M(z.PresentGrandTotal.Amount), M(z.PreviousGrandTotal.Amount),
                [
                    replaced.Total, t.Gross, t.VatableSales, t.Vat, t.VatExemptSales, t.ZeroRatedSales,
                    sc?.Discount ?? 0, pwd?.Discount ?? 0, naac?.Discount ?? 0, solo?.Discount ?? 0, others, t.Returns, t.Voids, deductions,
                    sc?.VatExemption ?? 0, pwd?.VatExemption ?? 0, otherVat, b.Returns.Vat, b.Voids.Vat, t.VatExemptions + b.Returns.Vat + b.Voids.Vat,
                    t.Vat - b.Returns.Vat - b.Voids.Vat - replaced.Vat, net, 0m, net,
                ],
                Count((int)(z.ZCounter ?? 0)), string.Empty);
        }

        // Replacements recorded on a day without a Z-reading of its own still count.
        foreach (var (day, m) in manual.OrderBy(x => x.Key))
        {
            var amounts = new decimal[24];
            (amounts[0], amounts[20], amounts[21], amounts[23]) = (m.Total, -m.Vat, -m.Total, -m.Total);
            Add(Day(day), string.Empty, string.Empty, string.Empty, string.Empty, amounts, string.Empty, "Handwritten invoices only");
        }

        var total = new List<string> { "Total", string.Empty, string.Empty, string.Empty, string.Empty };
        total.AddRange(sums.Skip(5).Take(24).Select(v => M(v)));
        total.AddRange([string.Empty, string.Empty, string.Empty]);
        return new Body(columns, rows, total,
            "One row per Z-reading of this terminal. VATable sales, VAT, exempt and zero-rated sales are before voids and returns, and already without "
            + "the VAT taken off for SC/PWD. VAT payable takes off the VAT on returns, voids and handwritten replacements. Net sales include VAT. "
            + "This system can't be reset, so the reset counter is always 0.");
    }

    /// <summary>Returns against sales that were already replaced: the handwritten booklet covers them, so they are not deducted twice.</summary>
    private async Task<(decimal Total, decimal Vat)> ReturnsOnReplacedAsync(IReadOnlyList<TerminalTotalEntry> covered, CancellationToken ct)
    {
        var ids = covered.Where(e => e.DocumentType == DocumentTypes.Return).Select(e => e.DocumentId).ToList();
        if (ids.Count == 0)
        {
            return (0, 0);
        }

        var returns = await sales.ListReturnsByIdsAsync(ids, ct);
        var replaced = (await manuals.ListForSalesAsync(returns.Select(r => r.SaleId).Distinct().ToList(), ct)).Select(m => m.SaleId).ToHashSet();
        var of = returns.Where(r => replaced.Contains(r.SaleId)).ToList();
        return (of.Sum(r => r.Total.Amount), of.Sum(r => r.VatAmount.Amount));
    }

    private sealed record BookLine(Sale Sale, Guid? Person, string Name, decimal Gross, decimal Vat, decimal Exempt, decimal Small, decimal Main, decimal Net);

    /// <summary>Annex E-2 to E-5: one row per beneficiary and sale, with the full ID and TIN as on their card.</summary>
    private async Task<Body> BookAsync(Actor actor, BirReportKind kind, DateTimeOffset fromUtc, DateTimeOffset toUtc, TimeZoneInfo zone,
        CancellationToken ct)
    {
        var code = kind switch
        {
            BirReportKind.SeniorBook => "SC",
            BirReportKind.PwdBook => "PWD",
            BirReportKind.AthleteBook => "NAAC",
            _ => "SOLO",
        };
        var lines = (await sales.ListSpecialAsync(actor.BranchId, fromUtc, toUtc, code, ct)).SelectMany(Lines).ToList();
        var ids = lines.Where(l => l.Person is not null).Select(l => l.Person!.Value).Distinct().ToList();
        var people = (await beneficiaries.ListByIdsAsync(ids, ct)).ToDictionary(b => b.Id);
        var rows = new List<IReadOnlyList<string>>();
        foreach (var l in lines)
        {
            var person = l.Person is { } id ? people.GetValueOrDefault(id) : null;
            var day = StoreTime.Day(l.Sale.OccurredAt, zone);
            var idText = await compliance.UnprotectOrNullAsync(person?.IdNumberProtected, ct) ?? string.Empty;
            var number = l.Sale.InvoiceNumber ?? l.Sale.Number;
            switch (kind)
            {
                case BirReportKind.SeniorBook or BirReportKind.PwdBook:
                    rows.Add(Row(Day(day), l.Name, idText, await compliance.UnprotectOrNullAsync(person?.TinProtected, ct) ?? string.Empty, number,
                        M(l.Gross), M(l.Vat), M(l.Exempt), M(l.Small), M(l.Main), M(l.Net)));
                    break;
                case BirReportKind.AthleteBook:
                    rows.Add(Row(Day(day), l.Name, idText, number, M(l.Gross), M(l.Small + l.Main), M(l.Net)));
                    break;
                default:
                    var birth = DateOnly.TryParseExact(await compliance.UnprotectOrNullAsync(person?.ChildBirthProtected, ct), "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var b) ? b : (DateOnly?)null;
                    rows.Add(Row(Day(day), l.Name, idText, await compliance.UnprotectOrNullAsync(person?.ChildNameProtected, ct) ?? string.Empty,
                        birth is { } d ? Day(d) : string.Empty, birth is { } bd ? Count(Age(bd, day)) : string.Empty, number, M(l.Gross),
                        M(l.Small + l.Main), M(l.Net)));
                    break;
            }
        }

        const string note = "Voided sales are left out. Items returned later are in the return and refund report.";
        var (gross, net) = (M(lines.Sum(l => l.Gross)), M(lines.Sum(l => l.Net)));
        var discount = M(lines.Sum(l => l.Small + l.Main));
        return kind switch
        {
            BirReportKind.SeniorBook or BirReportKind.PwdBook => new Body(
                ["Date", code == "SC" ? "Name of senior citizen" : "Name of person with disability", code == "SC" ? "OSCA / SC ID No." : "PWD ID No.", "TIN",
                    "SI No.", "Sales (VAT included)", "VAT amount", "VAT-exempt sales", "Discount 5%", "Discount 20%", "Net sales"],
                rows,
                Row("Total", Count(lines.Count), string.Empty, string.Empty, string.Empty, gross, M(lines.Sum(l => l.Vat)), M(lines.Sum(l => l.Exempt)),
                    M(lines.Sum(l => l.Small)), M(lines.Sum(l => l.Main)), net), note),
            BirReportKind.AthleteBook => new Body(
                ["Date", "Name of national athlete or coach", "PNSTM ID No.", "SI No.", "Gross sales", "Sales discount", "Net sales"],
                rows, Row("Total", Count(lines.Count), string.Empty, string.Empty, gross, discount, net), note),
            _ => new Body(
                ["Date", "Name of solo parent", "SPIC No.", "Name of child", "Birth date of child", "Age of child", "SI No.", "Gross sales", "Discount", "Net sales"],
                rows, Row("Total", Count(lines.Count), string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, gross, discount, net), note),
        };
    }

    private static IEnumerable<BookLine> Lines(Sale s)
    {
        if (s.Beneficiaries.Count > 0)
        {
            return s.Beneficiaries.Select(b => new BookLine(s, b.BeneficiaryId, b.Name, b.Gross.Amount, b.VatExemption.Amount,
                b.VatExemption.Amount > 0 ? b.Gross.Amount - b.VatExemption.Amount : 0m, 0m, b.SpecialDiscount.Amount, b.Net.Amount));
        }

        var special = s.Lines.Where(l => l.SpecialKind is not null).ToList();
        decimal Discount(SpecialDiscountKind kind) => special.Where(l => l.SpecialKind == kind).Sum(l => l.SpecialDiscount.Amount);
        return
        [
            new BookLine(s, s.BeneficiaryId, s.BeneficiaryName ?? "-", special.Sum(l => l.Gross.Amount), s.VatExemptions.Amount,
                special.Where(l => l.VatExemption.Amount > 0).Sum(l => l.Gross.Amount - l.VatExemption.Amount), Discount(SpecialDiscountKind.Bnpc),
                Discount(SpecialDiscountKind.Qualified), special.Sum(l => l.Net.Amount)),
        ];
    }

    private static int Age(DateOnly birth, DateOnly on) => on.Year - birth.Year - (on < birth.AddYears(on.Year - birth.Year) ? 1 : 0);
}
