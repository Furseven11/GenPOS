using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Sync;

/// <summary>A device of a store as the server knows it, with its last uploaded terminal snapshot.</summary>
public sealed record CloudCounter(Guid DeviceId, string DeviceName, bool Blocked, DateTimeOffset? LastUploadAt, string? StateJson, Guid? ContinuedBy);

/// <summary>Server store for terminal snapshots and continuations (Sprint 10 Step 3c). Always for one business.</summary>
public interface ICloudTerminalStore
{
    /// <summary>Keeps the snapshot with the highest snapshot number per device.</summary>
    Task SaveStateAsync(Guid tenantId, Guid branchId, Guid deviceId, long snapshotNo, string stateJson, DateTimeOffset at,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CloudCounter>> CountersAsync(Guid tenantId, Guid branchId, CancellationToken cancellationToken = default);

    /// <summary>Records that <paramref name="toDevice"/> continues <paramref name="fromDevice"/>. False when either already has one.</summary>
    Task<bool> RecordContinuationAsync(Guid tenantId, Guid fromDevice, Guid toDevice, DateTimeOffset at, CancellationToken cancellationToken = default);
}

public sealed class ContinueCounterException(string message) : Exception(message);

/// <summary>
/// Server side of restore from the cloud (Sprint 10 Step 3c). A new counter of a store can continue the invoice, void and
/// return series, Z-counter and grand total of another counter of the same store, so numbering never restarts after a
/// broken or lost device. Rules: the old counter must be blocked first (so two devices never use one series); each old
/// counter is continued once and each new counter continues at most one; the new counter must not have issued numbers.
/// Business and store come from the device token.
/// </summary>
public sealed class ContinueCounterHandler(ICloudTerminalStore store, IClock clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<CounterChoicesResponse> ChoicesAsync(Guid tenantId, Guid branchId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        var counters = await store.CountersAsync(tenantId, branchId, cancellationToken);
        return new CounterChoicesResponse(counters.Where(c => c.DeviceId != deviceId)
            .Select(c => new CounterChoiceDto(c.DeviceId, c.DeviceName, c.Blocked ? "Blocked" : "Active", c.LastUploadAt, State(c.StateJson), c.ContinuedBy))
            .ToList());
    }

    public async Task<TakeOverResponse> ContinueAsync(Guid tenantId, Guid branchId, Guid deviceId, Guid fromDeviceId,
        CancellationToken cancellationToken = default)
    {
        var counters = await store.CountersAsync(tenantId, branchId, cancellationToken);
        var from = counters.FirstOrDefault(c => c.DeviceId == fromDeviceId && c.DeviceId != deviceId)
                   ?? throw new ContinueCounterException("That counter is not another counter of this branch.");
        if (from.ContinuedBy == deviceId && State(from.StateJson) is { } again)
        {
            return new TakeOverResponse(from.DeviceId, from.DeviceName, again); // asked again after a failure on the device
        }

        if (!from.Blocked)
        {
            throw new ContinueCounterException($"Block {from.DeviceName} on the portal (Devices) first, so two counters never use the same numbers.");
        }

        if (State(from.StateJson) is not { } state)
        {
            throw new ContinueCounterException($"{from.DeviceName} never uploaded its numbers (it needs app 0.22.0 or later). Restore it from a backup file instead.");
        }

        if (State(counters.FirstOrDefault(c => c.DeviceId == deviceId)?.StateJson) is { SnapshotNo: > 0 })
        {
            throw new ContinueCounterException("This counter already issued its own numbers, so it can't continue another one.");
        }

        if (!await store.RecordContinuationAsync(tenantId, fromDeviceId, deviceId, clock.UtcNow, cancellationToken))
        {
            throw new ContinueCounterException(from.ContinuedBy is null
                ? "This counter already continues another one."
                : $"{from.DeviceName} was already continued by another counter.");
        }

        return new TakeOverResponse(from.DeviceId, from.DeviceName, state);
    }

    private static TerminalStateDto? State(string? json) => json is null ? null : JsonSerializer.Deserialize<TerminalStateDto>(json, Json);
}
