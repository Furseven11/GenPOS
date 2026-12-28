using System.Text.Json;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Portal;

/// <summary>One transfer on the portal, worked out from the log with the same rules as on the devices.</summary>
/// <param name="Late">Left more than <see cref="PortalTransfers.LateAfter"/> ago and the other store has counted nothing in.</param>
public sealed record PortalTransferRow(Guid Id, string Number, string FromStore, string ToStore, DateTimeOffset SentAt, string? SentByName,
    StockTransferStatus Status, StockTransferProblem Problem, bool Late, string Items, string Missing, decimal ValueSent, decimal ValueOpen,
    decimal ValueLost, DateTimeOffset? LastActivity);

public static class PortalTransfers
{
    public static readonly TimeSpan LateAfter = TimeSpan.FromDays(3);

    /// <summary>The report looks back this far; anything older has long been settled.</summary>
    public static readonly TimeSpan LookBack = TimeSpan.FromDays(365);

    /// <summary>Needs attention first, then newest first.</summary>
    public static IReadOnlyList<PortalTransferRow> Fold(IReadOnlyList<PortalTransferEvent> log, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(log);
        var rows = new List<PortalTransferRow>();
        foreach (var group in log.GroupBy(e => e.TransferId))
        {
            if (group.FirstOrDefault(e => e.Kind == StockTransferApplier.SentKind) is not { } first)
            {
                continue;
            }

            var t = JsonSerializer.Deserialize<TransferSentPayload>(first.PayloadJson, TransferEntryPayload.Json)!.ToTransfer(now);
            foreach (var e in group.Where(e => e.Kind == StockTransferApplier.EntryKind).OrderBy(e => e.Seq))
            {
                t.Apply(JsonSerializer.Deserialize<TransferEntryPayload>(e.PayloadJson, TransferEntryPayload.Json)!.ToEntry(), now);
            }

            string Text(StockTransferLine l, decimal q) =>
                $"{StockTransferQueries.QuantityText(q, l.UnitSize.Value, l.UnitCode, l.BaseUnitCode, System.Globalization.CultureInfo.InvariantCulture)} {l.ProductName}";
            rows.Add(new PortalTransferRow(t.Id, t.Number!, t.FromStoreName, t.ToStoreName, t.SentAt!.Value, t.SentByName, t.Status, t.Problem,
                t.Status == StockTransferStatus.OnTheWay && now - t.SentAt.Value > LateAfter,
                string.Join(", ", t.Lines.Select(l => Text(l, l.QuantityInBase.Value))),
                t.Status == StockTransferStatus.Difference
                    ? string.Join(", ", t.Lines.Where(l => l.Open.Value > 0).Select(l => Text(l, l.Open.Value)))
                    : string.Empty,
                t.ValueSent.Amount, t.ValueOpen.Amount, t.ValueLost.Amount, t.Entries.Count == 0 ? null : t.Entries.Max(e => e.OccurredAt)));
        }

        return rows.OrderByDescending(r => r.Problem != StockTransferProblem.None || r.Late || r.Status == StockTransferStatus.Difference)
            .ThenByDescending(r => r.SentAt).ToList();
    }

    /// <summary>What the owner should look at, for the dashboard.</summary>
    public static IEnumerable<PortalAttention> Attention(IReadOnlyList<PortalTransferRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        const string link = "/reports?tab=transfers";
        foreach (var r in rows)
        {
            if (r.Problem == StockTransferProblem.ReceivedTwice)
            {
                yield return new("transfer", $"Transfer {r.Number} was received twice at {r.ToStore}. A manager there takes one receipt back.", link);
            }
            else if (r.Problem == StockTransferProblem.ReceivedAfterCancel)
            {
                yield return new("transfer", $"Transfer {r.Number} was cancelled by {r.FromStore} but received at {r.ToStore}. A manager there takes the receipt back.", link);
            }
            else if (r.Late)
            {
                yield return new("transfer", $"Transfer {r.Number} from {r.FromStore} to {r.ToStore} has been on the way for more than {LateAfter.Days} days.", link);
            }
            else if (r.Status == StockTransferStatus.Difference)
            {
                yield return new("transfer", $"Transfer {r.Number}: goods are missing at {r.ToStore}. {r.FromStore} settles it on its counter.", link);
            }
        }
    }
}
