using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Cash;

/// <summary>
/// Z-readings (end of day, once per business day per terminal, the day's shifts closed, Z-counter never reset; one Z covers
/// one day and closes it) and the
/// readings history with reprints marked REPRINT.
/// </summary>
public sealed class ReadingHandler(
    IAuthorizationService authorization,
    ICashRepository cash,
    IReadingRepository readings,
    ITerminalTotalsRepository totals,
    ISaleRepository sales,
    IDocumentSeriesRepository series,
    CashSupport support,
    ComplianceService compliance,
    ReadingBreakdownBuilder breakdown,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public async Task<ZCheck> CheckZAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var (blocked, day, _, next) = await PrepareAsync(actor, cancellationToken);
        return new ZCheck(blocked is null, blocked, day?.Entries.Count ?? 0, next, day?.Day,
            day is not null && day.Day == StoreTime.Day(clock.UtcNow, await support.ZoneAsync(actor, cancellationToken)));
    }

    private async Task<(string? Blocked, OpenDay? Day, Reading? Last, long Next)> PrepareAsync(Actor actor, CancellationToken ct)
    {
        var last = await readings.GetLastZAsync(actor.DeviceId, ct);
        var next = ((await series.GetAsync(actor.DeviceId, SeriesType.ZReading, ct))?.LastNumber ?? 0) + 1;
        var today = StoreTime.Day(clock.UtcNow, await support.ZoneAsync(actor, ct));
        var day = await support.EarliestDayAsync(actor, last, ct);
        string? blocked = null;
        if (day?.OpenShift is { } open)
        {
            blocked = $"Shift {open.Number} is still open. Close it (count the cash) before the Z-reading.";
        }
        else if (day is null && await cash.GetOpenAsync(actor.DeviceId, ct) is { } empty)
        {
            blocked = $"Shift {empty.Number} is still open. Close it (count the cash) before the Z-reading.";
        }
        else if (day is null)
        {
            blocked = "Nothing to report since the last Z-reading.";
        }
        else if (day.Day > today)
        {
            blocked = "Today's Z-reading was already taken. The next one covers the next day.";
        }

        return (blocked, day, last, next);
    }

    public async Task<ZResult> TakeZAsync(PaperWidth width, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.ReadingsZ, approvalId, cancellationToken);
        var (blocked, day, last, _) = await PrepareAsync(actor, cancellationToken);
        if (blocked is not null || day is null)
        {
            throw new ValidationException(blocked ?? "Nothing to report since the last Z-reading.");
        }

        var (businessDate, entries, shifts, movements) = (day.Day, day.Entries, day.Shifts, day.Movements);
        var balance = await totals.GetBalanceAsync(actor.DeviceId, cancellationToken);
        var now = clock.UtcNow;
        var zone = await support.ZoneAsync(actor, cancellationToken);
        var header = await support.HeaderAsync(actor, now, cancellationToken);
        var names = await support.NamesAsync(movements.Select(m => m.UserId).Concat(shifts.Select(s => s.OpenedBy)).Append(actor.UserId),
            cancellationToken);
        var daySales = await sales.ListByIdsAsync(
            entries.Where(e => e.DocumentType == DocumentTypes.Sale).Select(e => e.DocumentId)
                .Concat(movements.Where(m => m.Kind == CashMovementKind.Sale).Select(m => m.DocumentId)).Distinct().ToList(), cancellationToken);
        var bir = await breakdown.ForEntriesAsync(actor.TenantId, entries, cancellationToken);
        var approver = actor.ApprovedBy is null ? null : await support.NameAsync(actor.ApprovedBy, cancellationToken);
        // Before this terminal's first Z, the grand total starts where it was carried over from a replaced terminal (0 otherwise).
        var previous = last?.PresentGrandTotal.Amount ?? (balance?.GrandTotal.Amount ?? 0m) - day.AllEntries.Sum(e => e.NetSales.Amount);
        var fromSequence = (last?.ToSequence ?? 0) + 1;
        var toSequence = entries.Count == 0 ? fromSequence - 1 : entries.Max(e => e.Sequence);
        var from = last?.PeriodTo ?? entries.Select(e => e.OccurredAt).Concat(shifts.Select(s => s.OpenedAt)).Min();
        // With later days still to report, the period ends at this day's last document or shift close.
        var to = now;
        if (day.MoreAfter)
        {
            to = entries.Select(e => e.OccurredAt).Concat(shifts.Select(s => s.ClosedAt ?? s.OpenedAt)).Append(from).Max();
        }

        if (balance is not null && entries.Count > 0 && entries[^1].GrandTotalAfter.Amount != previous + entries.Sum(e => e.NetSales.Amount))
        {
            throw new InvalidOperationException("The terminal totals do not add up to the previous Z-reading. Do not continue; contact support.");
        }

        Reading? reading = null;
        ReadingTotals? t = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var counter = long.Parse(await compliance.NextNumberAsync(actor, SeriesType.ZReading, ct), CultureInfo.InvariantCulture);
            var number = "Z-" + DocumentSeries.Format(counter);
            t = ReadingCalculator.Day(entries, shifts, movements, names, number, counter, businessDate, StoreTime.ToLocal(from, zone),
                StoreTime.ToLocal(to, zone), previous, names[actor.UserId], approver, daySales) with { Bir = bir };
            var journal = ReceiptBuilder.BuildReading(header, t, PaperWidth.Mm80);
            var totalsT = t;
            reading = Rule(() => new Reading(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, ReadingType.Z, number, counter, null, businessDate,
                from, to, fromSequence, toSequence, new Money(previous), new Money(totalsT.PresentGrandTotal!.Value), new Money(totalsT.Gross),
                new Money(totalsT.Net), JsonSerializer.Serialize(totalsT, ShiftHandler.Json), ReceiptBuilder.JournalText(journal), actor.UserId,
                actor.ApprovedBy, now));
            readings.Add(reading);
            foreach (var s in shifts)
            {
                Rule(() => s.MarkInZ(reading.Id));
            }

            await compliance.JournalAsync(actor, DocumentTypes.ZReading, reading.Id, number, journal, ct);
            await outbox.EnqueueAsync(CashEvents.ZReading, "reading", reading.Id,
                new
                {
                    reading.Id, actor.TenantId, actor.BranchId, actor.DeviceId, counter, BusinessDate = businessDate, fromSequence, toSequence,
                    PreviousGrandTotal = previous, PresentGrandTotal = totalsT.PresentGrandTotal, totalsT.Net, now,
                }, ct);
            await auditLog.AppendAsync(new AuditEntry("readings.z_taken", "reading", reading.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { number, counter, net = totalsT.Net, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return new ZResult(reading!.Id, reading.Number, reading.ZCounter!.Value, t!.Net, t.PresentGrandTotal!.Value,
            ReceiptBuilder.BuildReading(header, t, width));
    }

    public async Task<IReadOnlyList<ReadingRow>> ListAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var zone = await support.ZoneAsync(actor, cancellationToken);
        var list = await readings.ListAsync(actor.DeviceId, StoreTime.Bounds(from, zone).From, StoreTime.Bounds(to, zone).To, cancellationToken);
        return list.Select(r =>
        {
            var t = JsonSerializer.Deserialize<ReadingTotals>(r.TotalsJson, ShiftHandler.Json);
            var detail = r.Type == ReadingType.Z
                ? $"Z-counter {r.ZCounter} · grand total {r.PresentGrandTotal.Amount:N2}"
                : $"Shift {t?.ShiftNumber} · " + (t?.OverShort is { } os ? os == 0 ? "exact" : os < 0 ? $"short {-os:N2}" : $"over {os:N2}" : "open");
            return new ReadingRow(r.Id, r.Type, r.Number, r.BusinessDate, StoreTime.ToLocal(r.CreatedAt, zone), r.NetSales.Amount, r.GrossSales.Amount,
                detail);
        }).ToList();
    }

    /// <summary>A stored reading for viewing, or reprinting (marked REPRINT and kept in the e-journal).</summary>
    public async Task<ReceiptDocument> GetDocumentAsync(Guid readingId, PaperWidth width, bool reprint = false, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        var actor = reprint
            ? await authorization.EnsureAsync(Permissions.ReadingsX, approvalId, cancellationToken)
            : authorization.RequireSignedIn();
        var r = await readings.GetAsync(readingId, cancellationToken);
        if (r is null || r.TenantId != actor.TenantId)
        {
            throw new ValidationException("Reading not found.");
        }

        if (r.Type == ReadingType.Z && reprint)
        {
            actor = await authorization.EnsureAsync(Permissions.ReadingsZ, approvalId, cancellationToken);
        }

        var t = JsonSerializer.Deserialize<ReadingTotals>(r.TotalsJson, ShiftHandler.Json)
                ?? throw new InvalidOperationException("The reading's totals are missing.");
        var header = await support.HeaderAsync(actor, r.CreatedAt, cancellationToken);
        if (!reprint)
        {
            return ReceiptBuilder.BuildReading(header, t, width);
        }

        var zone = await support.ZoneAsync(actor, cancellationToken);
        var at = StoreTime.ToLocal(clock.UtcNow, zone);
        await unitOfWork.ExecuteAsync(ct => compliance.JournalAsync(actor, DocumentTypes.Reprint, r.Id, r.Number,
            ReceiptBuilder.BuildReading(header, t, PaperWidth.Mm80, at), ct), cancellationToken);
        return ReceiptBuilder.BuildReading(header, t, width, at);
    }

    private static T Rule<T>(Func<T> change)
    {
        try
        {
            return change();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }

    private static void Rule(Action change) => Rule(() =>
    {
        change();
        return true;
    });
}
