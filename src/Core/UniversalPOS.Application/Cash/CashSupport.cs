using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;

namespace UniversalPOS.Application.Cash;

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

    /// <summary>A reminder when an earlier business day has documents or shifts that no Z-reading covers yet.</summary>
    internal async Task<string?> MissedZAsync(Actor actor, CancellationToken ct)
    {
        var zone = await ZoneAsync(actor, ct);
        var today = StoreTime.Day(clock.UtcNow, zone);
        var last = await readings.GetLastZAsync(actor.DeviceId, ct);
        var entries = await totals.ListEntriesAsync(actor.DeviceId, last?.ToSequence ?? 0, ct);
        var shifts = await cash.ListUnreportedAsync(actor.DeviceId, ct);
        var earliest = entries.Select(e => e.OccurredAt).Concat(shifts.Select(s => s.OpenedAt)).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
        if (earliest == DateTimeOffset.MaxValue)
        {
            return null;
        }

        var day = StoreTime.Day(earliest, zone);
        return day < today
            ? $"No Z-reading yet for {day:MMM d, yyyy}. A manager should take it now (Readings → Z-reading); it covers everything since the last one."
            : null;
    }
}
