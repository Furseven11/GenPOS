using System.Globalization;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.Application.Reports;

public enum DeliveryPaid
{
    Paid = 0,
    Partly = 1,
    NotPaid = 2,

    /// <summary>The supplier was typed or left out, so nobody recorded whether it was paid.</summary>
    Unknown = 3,
}

/// <param name="Quantity">In <paramref name="Unit"/>, as it was entered.</param>
/// <param name="UnitCost">Of one <paramref name="Unit"/>.</param>
public sealed record DeliveryLine(string Name, string Sku, string? Unit, decimal Quantity, decimal UnitCost, decimal Total, DateOnly? ExpiresOn)
{
    /// <param name="inBase">The same quantity in the unit that <paramref name="costOfBase"/> is for.</param>
    public static DeliveryLine Of(string name, string sku, string? unit, decimal? entered, decimal inBase, decimal costOfBase, DateOnly? expiresOn)
    {
        var total = decimal.Round(inBase * costOfBase, 2, MidpointRounding.AwayFromZero);
        var quantity = entered is > 0 and var typed ? typed : inBase;
        return new DeliveryLine(name, sku, unit, quantity, quantity == 0 ? 0 : decimal.Round(inBase * costOfBase / quantity, 2, MidpointRounding.AwayFromZero), total, expiresOn);
    }
}

/// <param name="ReceivedAt">In the branch's own time.</param>
/// <param name="Place">The counter it was received on, or the owner portal.</param>
/// <param name="Owed">Null when it is not known.</param>
public sealed record DeliveryRow(Guid Id, string Number, DateTimeOffset ReceivedAt, string Branch, string Place, bool OnPortal, string? Supplier, Guid? SupplierId, string? Reference,
    string? Notes, decimal Total, decimal? Owed, DateOnly? DueOn, IReadOnlyList<DeliveryLine> Lines)
{
    public Guid BranchId { get; init; }

    public DeliveryPaid Paid => Owed is not { } owed ? DeliveryPaid.Unknown : owed <= 0 ? DeliveryPaid.Paid : owed < Total ? DeliveryPaid.Partly : DeliveryPaid.NotPaid;

    public string PaidText => DeliveryReport.Text(Paid);

    public decimal StillToPay => Owed ?? 0;
}

public enum DeliveryShow
{
    All = 0,
    Paid = 1,

    /// <summary>Not paid, or only a part of it.</summary>
    ToPay = 2,
}

/// <param name="Supplier">The name as on the delivery.</param>
/// <param name="Words">Of an item, or of a delivery or receipt number.</param>
public sealed record DeliveryFilter(string? Supplier = null, DeliveryShow Show = DeliveryShow.All, string? Words = null);

/// <summary>
/// The Delivery report (docs/SPRINT-54.md): goods received from suppliers and what is still to pay, the same on the counters and the owner portal. Cancelled ones are left out.
/// </summary>
public sealed record DeliveryReport(IReadOnlyList<DeliveryRow> Rows)
{
    public const string Note = "Cancelled deliveries are not counted. A payment to a supplier clears the oldest delivery first.";

    public decimal Total => Rows.Sum(r => r.Total);

    public decimal StillToPay => Rows.Sum(r => r.StillToPay);

    /// <summary>Of the deliveries where it is known.</summary>
    public decimal Paid => Rows.Where(r => r.Owed is not null).Sum(r => r.Total - r.StillToPay);

    public int PaidInFull => Rows.Count(r => r.Paid == DeliveryPaid.Paid);

    public int ToPay => Rows.Count(r => r.StillToPay > 0);

    public int Suppliers => Rows.Where(r => r.Supplier is not null).Select(r => r.Supplier!).Distinct(StringComparer.CurrentCultureIgnoreCase).Count();

    public IReadOnlyList<string> SupplierNames =>
        [.. Rows.Where(r => r.Supplier is not null).Select(r => r.Supplier!).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)];

    public DeliveryReport Only(DeliveryFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var words = filter.Words?.Trim();
        bool Has(string? text) => text?.Contains(words!, StringComparison.CurrentCultureIgnoreCase) == true;
        return new DeliveryReport([.. Rows
            .Where(r => filter.Supplier is null || string.Equals(r.Supplier, filter.Supplier, StringComparison.CurrentCultureIgnoreCase))
            .Where(r => filter.Show switch { DeliveryShow.Paid => r.Paid == DeliveryPaid.Paid, DeliveryShow.ToPay => r.StillToPay > 0, _ => true })
            .Where(r => string.IsNullOrEmpty(words) || Has(r.Number) || Has(r.Reference) || r.Lines.Any(l => Has(l.Name) || Has(l.Sku)))]);
    }

    public static string Text(DeliveryPaid paid) => paid switch
    {
        DeliveryPaid.Paid => "Paid",
        DeliveryPaid.Partly => "Partly paid",
        DeliveryPaid.NotPaid => "Not paid",
        _ => "Not recorded",
    };

    /// <summary>One line per item, so the file can be added up by item, by supplier or by delivery. What was paid stands on the delivery's first line only.</summary>
    public IReadOnlyList<IReadOnlyList<string>> FileRows(bool costs, bool branches)
    {
        static string N(decimal v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        static string M(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        static string D(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
        var rows = new List<IReadOnlyList<string>>();
        foreach (var r in Rows)
        {
            var first = true;
            foreach (var l in r.Lines.Count > 0 ? r.Lines : [new DeliveryLine(string.Empty, string.Empty, null, 0, 0, 0, null)])
            {
                string Once(string text) => first ? text : string.Empty;
                rows.Add([r.ReceivedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), r.Number, r.Supplier ?? string.Empty, r.Reference ?? string.Empty,
                    .. branches ? [r.Branch] : Array.Empty<string>(), r.Place, l.Name, l.Sku, N(l.Quantity), l.Unit ?? string.Empty, D(l.ExpiresOn),
                    .. costs ? [M(l.UnitCost), M(l.Total), Once(M(r.Total)), Once(r.Owed is { } owed ? M(owed) : string.Empty), Once(D(r.DueOn)), Once(r.PaidText)] : Array.Empty<string>()]);
                first = false;
            }
        }

        return rows;
    }

    public static IReadOnlyList<string> FileColumns(bool costs, bool branches) =>
        ["Date", "Delivery", "Supplier", "Supplier's receipt no.", .. branches ? ["Branch"] : Array.Empty<string>(), "Received on", "Item", "SKU", "Quantity", "Unit", "Expires",
            .. costs ? ["Cost each", "Item total", "Delivery total", "Still to pay", "Due", "Status"] : Array.Empty<string>()];
}

/// <summary>What is still to pay of each delivery. The server's reporting.settle_deliveries goes by the same rule.</summary>
public static class DeliveryDebts
{
    private sealed record Debt(Guid Id, DateTimeOffset At, decimal Amount, Guid? Delivery);

    /// <summary>
    /// Once the server has sent its deliveries its amounts count, and only the lines it does not have yet are added: payments and deliveries made on this device since.
    /// A device that was never linked works it out from its own lines alone.
    /// </summary>
    /// <returns>By delivery; for one that is missing the header's own amount stands.</returns>
    public static IReadOnlyDictionary<Guid, decimal> Open(DeliveryFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var result = new Dictionary<Guid, decimal>();
        var copied = facts.Deliveries.Where(d => d.FromServer).Select(d => d.Id).ToHashSet();
        foreach (var supplier in facts.Account.GroupBy(l => l.SupplierId))
        {
            // A line that was taken back doesn't count, nor does the one that took it back.
            var ids = supplier.Select(l => l.Id).ToHashSet();
            var takenBack = supplier.Where(l => l.ReversalOfId is not null).Select(l => l.ReversalOfId!.Value).ToHashSet();
            var lines = supplier.Where(l => !takenBack.Contains(l.Id) && (l.ReversalOfId is not { } of || !ids.Contains(of))).ToList();
            var alone = PaidOldestFirst(lines.Where(l => l.Amount > 0).Select(Of), lines);
            if (!facts.Copied)
            {
                alone.ToList().ForEach(d => result[d.Key] = d.Value);
                continue;
            }

            // A payment that was taken back here and not uploaded yet: the server still counts it, so the newest deliveries it may have cleared are owed again.
            var news = lines.Where(l => !l.Uploaded).ToList();
            var back = supplier.Where(l => !l.Uploaded && l.Type == nameof(SupplierTransactionType.PaymentReversal) && supplier.Any(o => o.Id == l.ReversalOfId && o.Uploaded)).Sum(l => l.Amount);
            var cancelled = supplier.Where(l => takenBack.Contains(l.Id) && l.DocumentId is not null).Select(l => l.DocumentId!.Value).ToHashSet();
            var server = new List<Debt>();
            foreach (var o in facts.Open.Where(o => o.SupplierId == supplier.Key && !cancelled.Contains(o.Id)).OrderByDescending(o => o.ReceivedAt).ThenByDescending(o => o.Id))
            {
                var again = Math.Min(back, o.Total - o.Owed);
                back -= again;
                server.Add(new Debt(o.Id, o.ReceivedAt, o.Owed + again, o.Id));
            }

            var together = PaidOldestFirst(server.Where(d => d.Amount > 0)
                .Concat(news.Where(l => l.Amount > 0).Select(Of)), news);
            together.ToList().ForEach(d => result[d.Key] = d.Value);

            // Uploaded a moment ago and not back yet.
            foreach (var d in alone.Where(d => !copied.Contains(d.Key) && !result.ContainsKey(d.Key)))
            {
                result[d.Key] = d.Value;
            }
        }

        return result;
    }

    private static Debt Of(SupplierAccountLine l) => new(l.Id, l.At, l.Amount, l.Type == nameof(SupplierTransactionType.Delivery) ? l.DocumentId : null);

    private static Dictionary<Guid, decimal> PaidOldestFirst(IEnumerable<Debt> debts, IEnumerable<SupplierAccountLine> payments)
    {
        var paid = -payments.Where(l => l.Amount < 0).Sum(l => l.Amount);
        var open = new Dictionary<Guid, decimal>();
        foreach (var debt in debts.OrderBy(d => d.At).ThenBy(d => d.Id))
        {
            var used = Math.Min(paid, debt.Amount);
            paid -= used;
            if (debt.Delivery is { } delivery)
            {
                open[delivery] = debt.Amount - used;
            }
        }

        return open;
    }
}
