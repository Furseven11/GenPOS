using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Sync;

/// <summary>
/// Device side: sends the new lines of the audit trail after a complete sync (docs/SPRINT-35.md). The records went first, and nothing here
/// holds them up. The audit trail itself stays on the device as it is; how far it was sent is an app setting.
/// </summary>
internal static class DeviceLogRunner
{
    /// <summary>How far back the first upload goes.</summary>
    public static readonly TimeSpan History = TimeSpan.FromDays(90);

    /// <summary>At most this many batches per sync, so a long history goes in steps.</summary>
    public const int MaxBatchesPerRun = 10;

    /// <summary>Uploaded as sales already: the portal shows those.</summary>
    private const string SaleCompleted = "sale.completed";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task RunAsync(IServiceProvider sp, IDeviceKeyStore keys, Guid deviceId, DateTimeOffset now, CancellationToken ct)
    {
        if (sp.GetService<ICloudDeviceLogApi>() is not { } api)
        {
            return;
        }

        var settings = sp.GetRequiredService<IAppSettingsRepository>();
        var audit = sp.GetRequiredService<IAuditLogQueries>();
        var unitOfWork = sp.GetRequiredService<IUnitOfWork>();
        var sent = long.TryParse(await settings.GetAsync(AppSettingKeys.SyncDeviceLogSent, ct), NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : 0;
        for (var i = 0; i < MaxBatchesPerRun; i++)
        {
            var next = await audit.AfterAsync(sent, DeviceLogRequest.MaxEntries, ct);
            if (next.Count == 0)
            {
                return;
            }

            // A restored backup also holds the lines of the device it came from: those are not this one's.
            var lines = next.Where(a => a.Action != SaleCompleted && a.OccurredAt >= now - History && (a.DeviceId is null || a.DeviceId == deviceId))
                .Select(ToDto).Where(e => e.IsClean()).ToList();
            if (lines.Count > 0)
            {
                var body = JsonSerializer.SerializeToUtf8Bytes(new DeviceLogRequest(lines), Json);
                try
                {
                    await api.SendAsync(body, Convert.ToBase64String(await keys.SignAsync(DeviceSigning.PushPayload(body), ct)), ct);
                }
                catch (CloudRequestException)
                {
                    return; // with the next sync; an older server gets them once it is updated
                }
            }

            sent = next[^1].Sequence;
            var done = sent.ToString(CultureInfo.InvariantCulture);
            await unitOfWork.ExecuteLowAsync(c => settings.SetAsync(AppSettingKeys.SyncDeviceLogSent, done, c), ct);
            if (next.Count < DeviceLogRequest.MaxEntries)
            {
                return;
            }
        }
    }

    internal static DeviceLogEntryDto ToDto(AuditLogItem a)
    {
        var facts = DeviceLogFacts.Read(a.NewValues);
        var before = DeviceLogFacts.Read(a.OldValues).Where(o => facts.TryGetValue(o.Key, out var now) && now != o.Value).ToDictionary();
        return new DeviceLogEntryDto(a.Id, a.Sequence, a.OccurredAt, a.Action, a.EntityType, a.EntityId, a.UserId, facts, before.Count == 0 ? null : before);
    }
}

/// <summary>Server side: files what a device sent. The device, branch and business come from its token.</summary>
public sealed class ReceiveDeviceLogHandler(ICloudDeviceLogStore store, IClock clock)
{
    public const string AppProblem = "app.problem";

    public async Task<DeviceLogResponse> HandleAsync(Guid deviceId, Guid tenantId, Guid branchId, DeviceLogRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // A line that isn't in the right form is left out: refusing it would stop every line after it.
        var lines = request.Entries.Where(e => e is not null && e.IsClean())
            .Select(e => e with { Facts = DeviceLogFacts.Clean(e.Facts), Before = DeviceLogFacts.Clean(e.Before) }).DistinctBy(e => e.Id).ToList();
        await store.AddAsync(tenantId, branchId, deviceId, lines, clock.UtcNow, cancellationToken);
        return new DeviceLogResponse(lines.Count);
    }

    /// <summary>An error inside the app, which the device reports for the provider (Sprint 18), is also a line in the owner's log.</summary>
    public Task AddProblemsAsync(Guid deviceId, Guid tenantId, Guid branchId, IReadOnlyList<AppProblemDto> problems, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(problems);
        var now = clock.UtcNow;
        return store.AddAsync(tenantId, branchId, deviceId, problems.Distinct().Select(p => new DeviceLogEntryDto(Guid.CreateVersion7(), 0, now, AppProblem, "device",
            deviceId, null, DeviceLogFacts.Clean(new Dictionary<string, string> { ["place"] = p.Place, ["version"] = p.AppVersion }))).ToList(), now, cancellationToken);
    }
}
