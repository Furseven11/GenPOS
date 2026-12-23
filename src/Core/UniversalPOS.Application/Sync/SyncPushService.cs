using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Sync;

/// <summary>
/// Device side of the upload (Sprint 10 Step 1): sends the outbox to <c>POST /api/sync/push</c> in order, in signed
/// batches, and records the server's answer on each row. Never deletes a row. A failed delivery waits longer each time
/// (30 s, 1 min, 2 min … up to 30 min) and keeps the order: nothing newer is sent while the oldest row waits.
/// Singleton; one run at a time (the timer and "Sync now" share it).
/// </summary>
public sealed class SyncPushService(
    IServiceScopeFactory scopes,
    IDeviceKeyStore keys,
    IDeviceCredentialVault vault,
    IClock clock) : ISyncService
{
    public const int BatchSize = 100;

    /// <summary>At most this many batches per run, so a long history uploads in steps without holding the app.</summary>
    public const int MaxBatchesPerRun = 20;

    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxRetry = TimeSpan.FromMinutes(30);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Wait before the next try after <paramref name="failures"/> failed deliveries of the same rows.</summary>
    public static TimeSpan Backoff(int failures)
    {
        var seconds = FirstRetry.TotalSeconds * Math.Pow(2, Math.Clamp(failures, 0, 16));
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxRetry.TotalSeconds));
    }

    public async Task<SyncRunResult> SyncNowAsync(CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken))
        {
            return new SyncRunResult(0, 0, 0, null); // a run is already going
        }

        try
        {
            return await RunAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SyncRunResult> DownloadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken); // two downloads at once would add the same records twice
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            if (await vault.GetAsync(cancellationToken) is not { } credential
                || await sp.GetRequiredService<IDeviceRepository>().GetAsync(credential.DeviceId, cancellationToken) is not { } self)
            {
                return new SyncRunResult(0, 0, 0, "This device is not linked to a cloud account.");
            }

            var api = sp.GetRequiredService<ICloudSyncApi>();
            var pulled = 0;
            while (true)
            {
                var (count, error) = await SyncPullRunner.RunAsync(scopes, api, self.TenantId, clock.UtcNow, cancellationToken);
                pulled += count;
                if (error is not null || count < SyncPullRunner.PageSize * SyncPullRunner.MaxPagesPerRun)
                {
                    return new SyncRunResult(0, 0, pulled, error);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SyncRunResult> RunAsync(CancellationToken ct)
    {
        var credential = await vault.GetAsync(ct);
        if (credential is null)
        {
            return new SyncRunResult(0, 0, 0, "This device is not linked to a cloud account.");
        }

        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var outbox = sp.GetRequiredService<IOutboxSender>();
        var api = sp.GetRequiredService<ICloudSyncApi>(); // typed HTTP client: resolved per run, never held by this singleton
        if (await sp.GetRequiredService<DeviceAccessState>().GetRevokedAtAsync(ct) is not null)
        {
            return new SyncRunResult(0, 0, 0, "The cloud no longer accepts this device. The owner can reconnect it in Settings › Cloud account.");
        }

        await RecordAsync(sp, AppSettingKeys.SyncLastAttemptAt, Now(), ct);
        await RenewLicenceAsync(sp, credential.DeviceId, ct);
        await TerminalState.EnqueueIfChangedAsync(sp, credential.DeviceId, ct);
        var appVersion = (await sp.GetRequiredService<IDeviceRepository>().GetAsync(credential.DeviceId, ct))?.AppVersion;
        int pushed = 0, rejected = 0;
        for (var i = 0; i < MaxBatchesPerRun; i++)
        {
            var batch = await outbox.NextBatchAsync(BatchSize, ct);
            if (batch.Count == 0)
            {
                break;
            }

            if (batch[0].NextAttemptAt is { } wait && wait > clock.UtcNow)
            {
                // Keep the order: the oldest rows are waiting for their next try.
                return new SyncRunResult(pushed, rejected, 0, await ReadAsync(sp, AppSettingKeys.SyncLastError, ct));
            }

            var request = new PushBatchRequest(Guid.CreateVersion7(), credential.DeviceId, batch.Select(ToDto).ToList(), appVersion);
            var body = JsonSerializer.SerializeToUtf8Bytes(request, Json);
            PushBatchResponse response;
            try
            {
                var signature = await keys.SignAsync(DeviceSigning.PushPayload(body), ct);
                response = await api.PushAsync(body, Convert.ToBase64String(signature), ct);
            }
            catch (CloudRequestException ex)
            {
                var ids = batch.Select(b => b.EventId).ToList();
                await outbox.MarkFailedAsync(ids, ex.Message, clock.UtcNow + Backoff(batch[0].RetryCount), ct);
                await RecordAsync(sp, AppSettingKeys.SyncLastError, ex.Message, ct);
                return new SyncRunResult(pushed, rejected, 0, ex.Message);
            }

            var accepted = new List<Guid>();
            var known = batch.Select(b => b.EventId).ToHashSet();
            foreach (var ack in response.Results.Where(r => known.Contains(r.EventId)))
            {
                if (ack.Status == SyncAckStatus.Rejected)
                {
                    await outbox.MarkRejectedAsync(ack.EventId, ack.Error ?? "Refused by the server.", ct);
                    rejected++;
                }
                else
                {
                    accepted.Add(ack.EventId);
                }
            }

            await outbox.MarkAckedAsync(accepted, clock.UtcNow, ct);
            pushed += accepted.Count;
            var unanswered = known.Except(response.Results.Select(r => r.EventId)).ToList();
            if (unanswered.Count > 0)
            {
                const string missing = "The server did not answer for some records; they will be sent again.";
                await outbox.MarkFailedAsync(unanswered, missing, clock.UtcNow + Backoff(batch[0].RetryCount), ct);
                await RecordAsync(sp, AppSettingKeys.SyncLastError, missing, ct);
                return new SyncRunResult(pushed, rejected, 0, missing);
            }

            if (batch.Count < BatchSize)
            {
                break;
            }
        }

        // Step 3: after a clean upload, download what changed on the server (products, prices …). Server wins.
        var pulled = 0;
        if (await sp.GetRequiredService<IDeviceRepository>().GetAsync(credential.DeviceId, ct) is { } self)
        {
            var (count, pullError) = await SyncPullRunner.RunAsync(scopes, api, self.TenantId, clock.UtcNow, ct);
            pulled = count;
            if (pullError is null && sp.GetService<ICloudTransferApi>() is { } transfers)
            {
                (count, pullError) = await SyncPullRunner.RunTransfersAsync(scopes, transfers, self.TenantId, clock.UtcNow, ct);
                pulled += count;
            }

            if (pullError is null && sp.GetService<ICloudGadgetApi>() is { } gadgets)
            {
                (count, pullError) = await SyncPullRunner.RunStoreAsync(scopes, gadgets, self.TenantId, clock.UtcNow, ct);
                pulled += count;
            }

            if (pullError is not null)
            {
                await RecordAsync(sp, AppSettingKeys.SyncLastError, pullError, ct);
                return new SyncRunResult(pushed, rejected, pulled, pullError);
            }
        }

        await RecordAsync(sp, AppSettingKeys.SyncLastSuccessAt, Now(), ct);
        await RecordAsync(sp, AppSettingKeys.SyncLastError, string.Empty, ct);
        await ReportProblemsAsync(sp, ct);
        return new SyncRunResult(pushed, rejected, pulled, null);
    }

    /// <summary>
    /// Fetches the plan again (Sprint 11), so a longer trial or a paid plan reaches the device with its next contact. No answer
    /// changes nothing: the device goes on with the plan it has, and the upload reports connection problems itself.
    /// </summary>
    private static async Task RenewLicenceAsync(IServiceProvider sp, Guid deviceId, CancellationToken ct)
    {
        var gate = sp.GetRequiredService<LicenceGate>();
        var unitOfWork = sp.GetRequiredService<IUnitOfWork>();
        SignedLicence? licence = null;
        try
        {
            if (await sp.GetRequiredService<DeviceTokenProvider>().GetAccessTokenAsync(false, ct) is { } token)
            {
                licence = await sp.GetRequiredService<ICloudDeviceApi>().GetLicenceAsync(token, ct);
            }
        }
        catch (CloudRequestException)
        {
            // Offline, or a server from before plans existed.
        }

        if (licence is not null && await sp.GetRequiredService<IDeviceRepository>().GetAsync(deviceId, ct) is { } device)
        {
            try
            {
                await unitOfWork.ExecuteAsync(c => gate.KeepAsync(licence, deviceId, device.TenantId, c), ct);
            }
            catch (CloudRequestException ex)
            {
                await RecordAsync(sp, AppSettingKeys.SyncLastError, ex.Message, ct);
            }
        }
        else
        {
            await unitOfWork.ExecuteAsync(gate.RememberTimeAsync, ct);
        }

        sp.GetRequiredService<ICurrentSession>().ApplyPlan(await gate.NotInPlanAsync(ct));
    }

    /// <summary>Tells the provider what went wrong inside the app (Sprint 18). The records went first, and a failure here changes nothing for them.</summary>
    private static async Task ReportProblemsAsync(IServiceProvider sp, CancellationToken ct)
    {
        if (sp.GetService<IAppProblemLog>() is not { } log || log.Read() is not { Count: > 0 } problems)
        {
            return;
        }

        try
        {
            if (await sp.GetRequiredService<DeviceTokenProvider>().GetAccessTokenAsync(false, ct) is not { } token)
            {
                return;
            }

            await sp.GetRequiredService<ICloudDeviceApi>().ReportProblemsAsync(token, new ReportAppProblemsRequest(problems), ct);
        }
        catch (CloudRequestException ex) when (ex.StatusCode is not (400 or 404))
        {
            return; // sent with a later upload
        }
        catch (CloudRequestException)
        {
            // A server that doesn't know these reports: they would be refused every time.
        }

        log.Remove(problems.Count);
    }

    private static SyncEventDto ToDto(OutboxItem item)
    {
        using var doc = JsonDocument.Parse(item.PayloadJson);
        return new SyncEventDto(item.EventId, item.EventType, item.AggregateType, item.AggregateId, item.SchemaVersion,
            item.OccurredAt, doc.RootElement.Clone());
    }

    private string Now() => clock.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    private static Task<string?> ReadAsync(IServiceProvider sp, string key, CancellationToken ct) =>
        sp.GetRequiredService<IAppSettingsRepository>().GetAsync(key, ct);

    private static Task RecordAsync(IServiceProvider sp, string key, string value, CancellationToken ct)
    {
        var settings = sp.GetRequiredService<IAppSettingsRepository>();
        return sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(c => settings.SetAsync(key, value, c), ct);
    }
}

/// <summary>What the Sync screen and the header warning show.</summary>
public sealed record SyncStatusView(
    bool IsLinked,
    int Pending,
    int Rejected,
    DateTimeOffset? OldestPendingAt,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastAttemptAt,
    string? LastError,
    string? LastRejectError,
    int WarnAfterHours,
    bool ShowWarning,
    int WaitingDownloads = 0,
    string? WaitingDownloadReason = null);

public sealed record SetSyncWarningCommand(int Hours);

/// <summary>Device side: the Sync screen (Settings › Sync) and the "not synced" warning.</summary>
public sealed class SyncStatusHandler(
    IAuthorizationService authorization,
    IOutboxSender outbox,
    IAppSettingsRepository settings,
    IDeviceCredentialVault vault,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    DeviceContextReader deviceContext,
    IClock clock)
{
    public const int DefaultWarnAfterHours = 24;

    public static readonly IReadOnlyList<int> WarnChoices = [6, 12, 24, 48, 72];

    public async Task<SyncStatusView> GetAsync(CancellationToken cancellationToken = default)
    {
        authorization.RequireSignedIn();
        var linked = await vault.GetAsync(cancellationToken) is not null;
        var summary = await outbox.SummaryAsync(cancellationToken);
        var lastSuccess = await TimeAsync(AppSettingKeys.SyncLastSuccessAt, cancellationToken);
        var linkedAt = await TimeAsync(AppSettingKeys.CloudLinkedAt, cancellationToken);
        var hours = int.TryParse(await settings.GetAsync(AppSettingKeys.SyncWarnAfterHours, cancellationToken), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var h) && WarnChoices.Contains(h) ? h : DefaultWarnAfterHours;
        var error = await settings.GetAsync(AppSettingKeys.SyncLastError, cancellationToken);
        var waiting = await SyncPullRunner.ProblemsAsync(settings, cancellationToken);

        // Warn only when something is waiting and the last good upload (or the link, if none yet) is too old.
        var since = lastSuccess ?? linkedAt;
        var warn = linked && summary.Pending > 0 && since is { } s && clock.UtcNow - s > TimeSpan.FromHours(hours);
        return new SyncStatusView(linked, summary.Pending, summary.Rejected, summary.OldestPendingAt, lastSuccess,
            await TimeAsync(AppSettingKeys.SyncLastAttemptAt, cancellationToken), string.IsNullOrEmpty(error) ? null : error,
            summary.LastRejectError, hours, warn, waiting.Count, waiting.LastOrDefault()?.Reason);
    }

    public async Task SetWarningAsync(SetSyncWarningCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!WarnChoices.Contains(command.Hours))
        {
            throw new Common.ValidationException("Choose 6, 12, 24, 48 or 72 hours.");
        }

        var actor = await authorization.EnsureAsync(Domain.Identity.Permissions.SettingsEdit, null, cancellationToken);
        var context = await deviceContext.GetAsync(cancellationToken);
        await unitOfWork.ExecuteAsync(async c =>
        {
            await settings.SetAsync(AppSettingKeys.SyncWarnAfterHours, command.Hours.ToString(CultureInfo.InvariantCulture), c);
            await auditLog.AppendAsync(new AuditEntry("sync.warning_hours_set", "device", context?.DeviceId ?? Guid.Empty, actor.TenantId,
                actor.BranchId, context?.DeviceId, actor.UserId, NewValues: AuditJson.Of(new { command.Hours })), c);
        }, cancellationToken);
    }

    private async Task<DateTimeOffset?> TimeAsync(string key, CancellationToken ct) =>
        DateTimeOffset.TryParse(await settings.GetAsync(key, ct), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToUniversalTime()
            : null;
}
