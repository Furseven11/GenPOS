using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Compliance;

namespace UniversalPOS.Application.Cash;

/// <summary>The earliest business day without a Z-reading.</summary>
/// <param name="Entries">The day's documents, in sequence.</param>
/// <param name="AllEntries">Every document since the last Z, later days included.</param>
/// <param name="OpenShift">The shift of that day when it is still open: it must be closed before the Z.</param>
/// <param name="MoreAfter">Later days have documents or shifts too.</param>
internal sealed record OpenDay(DateOnly Day, IReadOnlyList<TerminalTotalEntry> Entries, IReadOnlyList<CashSession> Shifts,
    IReadOnlyList<CashMovement> Movements, IReadOnlyList<TerminalTotalEntry> AllEntries, CashSession? OpenShift, bool MoreAfter);

/// <summary>Shared lookups of the cash screens: document header, store time zone, user names, the missed-Z check.</summary>
public sealed class CashSupport(
    IBranchRepository branches,
    IBusinessProfileRepository profiles,
    IUserRepository users,
    IReadingRepository readings,
    ITerminalTotalsRepository totals,
    ICashRepository cash,
    ComplianceService compliance,
    IClock clock)
{
    internal async Task<DocumentHeader> HeaderAsync(Actor actor, DateTimeOffset at, CancellationToken ct)
    {
        var branch = await branches.GetAsync(actor.BranchId, ct);
        var profile = await profiles.GetByTenantAsync(actor.TenantId, ct);
        var registration = await compliance.RegistrationAsync(actor.DeviceId, at, ct);
        return new DocumentHeader(profile?.DisplayName ?? "Store", branch?.Name ?? string.Empty, branch?.Address, registration);
    }

    internal async Task<TimeZoneInfo> ZoneAsync(Actor actor, CancellationToken ct) =>
        StoreTime.Zone((await branches.GetAsync(actor.BranchId, ct))?.TimeZone);

    internal async Task<string> NameAsync(Guid? userId, CancellationToken ct) =>
        userId is { } id ? (await users.GetAsync(id, ct))?.DisplayName ?? "?" : "?";

    internal async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, string>();
        foreach (var id in userIds.Distinct())
        {
            result[id] = await NameAsync(id, ct);
        }

        return result;
    }

    /// <summary>
    /// The documents and shifts of the earliest business day that no Z-reading covers yet. A shift's business day is the day it
    /// was opened, and everything done in it belongs to that day, so a shop that sells past midnight closes one day. A document
    /// without a shift has its own day. Records dated on or before the last Z (from before this rule) count on the day after it.
    /// </summary>
    internal async Task<OpenDay?> EarliestDayAsync(Actor actor, Reading? last, CancellationToken ct)
    {
        var zone = await ZoneAsync(actor, ct);
        var entries = await totals.ListEntriesAsync(actor.DeviceId, last?.ToSequence ?? 0, ct);
        var shifts = await cash.ListUnreportedAsync(actor.DeviceId, ct);
        var open = await cash.GetOpenAsync(actor.DeviceId, ct);
        if (entries.Count == 0 && shifts.Count == 0)
        {
            return null;
        }

        DateOnly Count(DateOnly day) => last is not null && day <= last.BusinessDate ? last.BusinessDate.AddDays(1) : day;
        var shiftDays = shifts.ToDictionary(s => s.Id, s => Count(StoreTime.Day(s.OpenedAt, zone)));
        if (open is not null)
        {
            shiftDays[open.Id] = Count(StoreTime.Day(open.OpenedAt, zone));
        }

        var movements = await cash.ListMovementsAsync(shiftDays.Keys.ToList(), ct);
        var documentShift = movements.GroupBy(m => m.DocumentId).ToDictionary(g => g.Key, g => g.First().SessionId);
        DateOnly DayOf(TerminalTotalEntry e) => documentShift.TryGetValue(e.DocumentId, out var s)
            ? shiftDays[s]
            : Count(StoreTime.Day(e.OccurredAt, zone));

        var day = entries.Select(DayOf).Concat(shifts.Select(s => shiftDays[s.Id])).Min();
        // Totals are covered in sequence, without gaps: a later-day document ends the day even when an earlier-dated one follows it.
        var covered = entries.OrderBy(e => e.Sequence).TakeWhile(e => DayOf(e) <= day).ToList();
        var coveredShifts = shifts.Where(s => shiftDays[s.Id] <= day).ToList();
        var ids = coveredShifts.Select(s => s.Id).ToHashSet();
        return new OpenDay(day, covered, coveredShifts, movements.Where(m => ids.Contains(m.SessionId)).ToList(), entries,
            open is not null && shiftDays[open.Id] <= day ? open : null,
            covered.Count < entries.Count || coveredShifts.Count < shifts.Count || (open is not null && shiftDays[open.Id] > day));
    }

    /// <summary>Whether the sale is covered by a Z-reading of this counter.</summary>
    internal async Task<bool> IsInZAsync(Actor actor, Guid saleId, CancellationToken ct)
    {
        var last = await readings.GetLastZAsync(actor.DeviceId, ct);
        return last is not null && (await totals.ListEntriesAsync(actor.DeviceId, last.ToSequence, ct)).All(e => e.DocumentId != saleId);
    }

    /// <summary>
    /// After a day's Z-reading nothing more is recorded for that day (RMO 24-2023): refuses a new shift or document whose
    /// business day is closed already.
    /// </summary>
    internal async Task EnsureDayOpenAsync(Actor actor, CashSession? shift, CancellationToken ct)
    {
        var zone = await ZoneAsync(actor, ct);
        var now = clock.UtcNow;
        var today = StoreTime.Day(now, zone);
        var day = shift is null ? today : StoreTime.Day(shift.OpenedAt, zone);
        var last = await readings.GetLastZAsync(actor.DeviceId, ct);
        if (last is not null && day <= last.BusinessDate)
        {
            throw new ValidationException(today > last.BusinessDate
                ? $"Shift {shift!.Number} belongs to {day:MMM d, yyyy}, and that day's Z-reading was already taken. Close the shift, then open a new one."
                : $"The Z-reading of {last.BusinessDate:MMM d, yyyy} was already taken, so that day is closed on this counter. Sell again on the next day. " +
                  $"If today is not {today:MMM d, yyyy}, correct the date of this device.");
        }

        if (shift is not null && now - shift.OpenedAt > MaxRegisteredShift && await compliance.RegistrationAsync(actor.DeviceId, now, ct) is not null)
        {
            throw new ValidationException($"Shift {shift.Number} has been open for more than 24 hours. Close it and take the Z-reading, then open a new one.");
        }
    }

    /// <summary>On a counter registered with the BIR a shift ends within a day, so every day gets its own Z-reading.</summary>
    internal static readonly TimeSpan MaxRegisteredShift = TimeSpan.FromHours(24);

    /// <summary>A reminder when an earlier business day has documents or shifts that no Z-reading covers yet.</summary>
    internal async Task<string?> MissedZAsync(Actor actor, CancellationToken ct)
    {
        var zone = await ZoneAsync(actor, ct);
        var today = StoreTime.Day(clock.UtcNow, zone);
        var last = await readings.GetLastZAsync(actor.DeviceId, ct);
        var earliest = await EarliestDayAsync(actor, last, ct);
        return earliest is not null && earliest.Day < today
            ? $"No Z-reading yet for {earliest.Day:MMM d, yyyy}. A manager should take it now (Readings → Z-reading); it covers that day only."
            : null;
    }
}
