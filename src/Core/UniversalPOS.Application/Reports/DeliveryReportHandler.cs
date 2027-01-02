using System.Globalization;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.Application.Reports;

/// <param name="ShowsCost">False when the user may not see costs: costs, totals and what is paid are then left out.</param>
public sealed record DeliveryReportView(DateOnly From, DateOnly To, bool ShowsCost, string Branch, DeliveryReport Report);

/// <summary>The Delivery report on a counter (docs/SPRINT-54.md): every delivery of its branch, from all counters and the owner portal.</summary>
public sealed class DeliveryReportHandler(IAuthorizationService authorization, PermissionResolver permissionResolver, IDeliveryRepository deliveries, CashSupport support,
    IBranchRepository branches, BusinessAreas areas)
{
    public async Task<DeliveryReportView> ViewAsync(DateOnly from, DateOnly to, BusinessArea? area = null, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.ReportsView, approvalId, cancellationToken);
        if (to < from)
        {
            throw new ValidationException("The end date is before the start date.");
        }

        if (to.DayNumber - from.DayNumber > 366)
        {
            throw new ValidationException("Choose a period of at most a year.");
        }

        var zone = await support.ZoneAsync(actor, cancellationToken);
        var costs = (await permissionResolver.ResolveAsync(actor.ApprovedBy ?? actor.UserId, actor.BranchId, cancellationToken)).Has(Permissions.InventoryCostsView);

        // With one service on, all stock is its own, as on its Stock screen.
        var service = area is { } one && await areas.ActiveAsync(actor.TenantId, cancellationToken) != one ? area : null;
        var facts = await deliveries.FactsAsync(actor.BranchId, StoreTime.Bounds(from, zone).From, StoreTime.Bounds(to, zone).To, service, cancellationToken);
        var open = DeliveryDebts.Open(facts);
        var own = facts.Account.Where(l => l.Type == nameof(SupplierTransactionType.Delivery) && l.DocumentId is not null).ToLookup(l => l.DocumentId!.Value);
        var branch = (await branches.GetAsync(actor.BranchId, cancellationToken))?.Name ?? string.Empty;
        var rows = facts.Deliveries.Select(d =>
        {
            var lines = facts.Lines[d.Id].ToList();
            var line = own[d.Id].FirstOrDefault();
            var total = d.FromServer ? d.Total : line?.Amount ?? lines.Sum(l => l.Total);
            decimal? owed = open.TryGetValue(d.Id, out var left) ? left : d.Owed;
            return new DeliveryRow(d.Id, d.Number, TimeZoneInfo.ConvertTime(d.ReceivedAt, zone), branch, d.OnPortal ? "Owner portal" : d.Counter ?? (d.Own ? "This counter" : "A counter"),
                d.OnPortal, d.Supplier, d.SupplierId, d.Reference, d.Notes, costs ? total : 0, costs ? owed : null, costs && owed > 0 ? d.DueOn ?? line?.DueOn : null,
                costs ? lines : lines.ConvertAll(l => l with { UnitCost = 0, Total = 0 })) { BranchId = actor.BranchId };
        });
        return new DeliveryReportView(from, to, costs, branch, new DeliveryReport([.. rows]));
    }

    /// <summary>The deliveries on screen as CSV, one line per item (needs reports.export).</summary>
    public async Task<ExportFile> ExportAsync(DateOnly from, DateOnly to, DeliveryFilter filter, BusinessArea? area = null, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAsync(Permissions.ReportsExport, approvalId, cancellationToken);
        var view = await ViewAsync(from, to, area, null, cancellationToken);
        var rows = view.Report.Only(filter).FileRows(view.ShowsCost, branches: false);
        return ReportsHandler.ToCsv(new ReportTable("Delivery report", from, to, DeliveryReport.FileColumns(view.ShowsCost, branches: false),
            [.. rows.Select(r => (IReadOnlyList<string>)[.. r.Select(Csv.ProtectText)])], null, null), "delivery-report" + (area is { } a ? "-" + a.ToString().ToLowerInvariant() : string.Empty));
    }

    /// <summary>The list for the receipt printer: two lines for each delivery, and the totals.</summary>
    public static ReceiptDocument ToReceipt(DeliveryReportView view, DeliveryReport shown, string title, PaperWidth width, int maxRows = 60)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(shown);
        List<ReceiptLine> lines =
        [
            new ReceiptTextLine(title.ToUpperInvariant(), ReceiptAlignment.Center, Bold: true),
            new ReceiptTextLine(view.Branch, ReceiptAlignment.Center),
            new ReceiptTextLine(view.From == view.To ? Day(view.From) : $"{Day(view.From)} to {Day(view.To)}", ReceiptAlignment.Center),
            new ReceiptSeparatorLine(),
        ];
        foreach (var r in shown.Rows.Take(maxRows))
        {
            lines.Add(new ReceiptColumnsLine($"{r.ReceivedAt.ToString("MMM d", CultureInfo.InvariantCulture)} {r.Supplier ?? "No supplier"}", view.ShowsCost ? Peso(r.Total) : Items(r)));
            lines.Add(new ReceiptColumnsLine("  " + r.Number, !view.ShowsCost ? string.Empty : r.Paid == DeliveryPaid.Partly ? "To pay " + Peso(r.StillToPay) : r.PaidText));
        }

        if (shown.Rows.Count > maxRows)
        {
            lines.Add(new ReceiptTextLine($"... {shown.Rows.Count - maxRows} more (export CSV)"));
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("Deliveries", shown.Rows.Count.ToString(CultureInfo.InvariantCulture), true));
        if (view.ShowsCost)
        {
            lines.Add(new ReceiptColumnsLine("Total cost", Peso(shown.Total), true));
            lines.Add(new ReceiptColumnsLine("Still to pay", Peso(shown.StillToPay), true));
        }

        lines.Add(new ReceiptFeedLine(3));
        return new ReceiptDocument(width, lines);
    }

    /// <summary>One delivery with its items.</summary>
    public static ReceiptDocument ToReceipt(DeliveryRow r, bool costs, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(r);
        List<ReceiptLine> lines =
        [
            new ReceiptTextLine("DELIVERY", ReceiptAlignment.Center, Bold: true),
            new ReceiptTextLine(r.Supplier ?? "No supplier", ReceiptAlignment.Center, Bold: true),
            new ReceiptTextLine(r.ReceivedAt.ToString("MMM d, yyyy h:mm tt", CultureInfo.InvariantCulture), ReceiptAlignment.Center),
            new ReceiptSeparatorLine(),
            new ReceiptColumnsLine("Number", r.Number),
        ];
        if (r.Reference is { } reference)
        {
            lines.Add(new ReceiptColumnsLine("Supplier's receipt no.", reference));
        }

        lines.Add(new ReceiptColumnsLine("Branch", r.Branch));
        lines.Add(new ReceiptColumnsLine("Received on", r.Place));
        lines.Add(new ReceiptSeparatorLine());
        foreach (var l in r.Lines)
        {
            lines.Add(new ReceiptTextLine(l.Name));
            var quantity = $"  {l.Quantity.ToString("#,0.####", CultureInfo.InvariantCulture)} {l.Unit}".TrimEnd();
            lines.Add(new ReceiptColumnsLine(costs ? $"{quantity} x {Peso(l.UnitCost)}" : quantity, costs ? Peso(l.Total) : string.Empty));
            if (l.ExpiresOn is { } day)
            {
                lines.Add(new ReceiptTextLine("  Expires " + Day(day)));
            }
        }

        lines.Add(new ReceiptSeparatorLine());
        if (costs)
        {
            lines.Add(new ReceiptColumnsLine("Total cost", Peso(r.Total), true));
            if (r.Owed is not null)
            {
                lines.Add(new ReceiptColumnsLine("Paid", Peso(r.Total - r.StillToPay)));
                lines.Add(new ReceiptColumnsLine("Still to pay", Peso(r.StillToPay), true));
            }

            if (r.DueOn is { } due && r.StillToPay > 0)
            {
                lines.Add(new ReceiptColumnsLine("Due", Day(due)));
            }
        }

        if (r.Notes is { } notes)
        {
            lines.Add(new ReceiptTextLine(notes));
        }

        lines.Add(new ReceiptFeedLine(3));
        return new ReceiptDocument(width, lines);
    }

    private static string Items(DeliveryRow r) => $"{r.Lines.Count} {(r.Lines.Count == 1 ? "item" : "items")}";

    private static string Day(DateOnly day) => day.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);

    private static string Peso(decimal amount) => amount.ToString("#,0.00", CultureInfo.InvariantCulture);
}
