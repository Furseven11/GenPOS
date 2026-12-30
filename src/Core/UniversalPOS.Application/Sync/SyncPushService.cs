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
    StockSyncState stockState,
    IClock clock,
    PictureSync? pictures = null) : ISyncService
{
    public const int BatchSize = 100;

    /// <summary>At most this many batches per run, so a long history uploads in steps without holding the app.</summary>
    public const int MaxBatchesPerRun = 20;

    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxRetry = TimeSpan.FromMinutes(30);

    /// <summary>Without the cloud for this long: the log says so once it is back.</summary>
    public static readonly TimeSpan NotedGap = TimeSpan.FromMinutes(15);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _fullRun;

    /// <summary>Wait before the next try after <paramref name="failures"/> failed deliveries of the same rows.</summary>
    public static TimeSpan Backoff(int failures)
    {
        var seconds = FirstRetry.TotalSeconds * Math.Pow(2, Math.Clamp(failures, 0, 16));
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxRetry.TotalSeconds));
    }

    public async Task<SyncRunResult> SyncNowAsync(CancellationToken cancellationToken = default)
    {
        if (_fullRun)
        {
            return new SyncRunResult(0, 0, 0, null); // a run is already going
        }

        await _gate.WaitAsync(cancellationToken); // after a short upload or download of the live sync
        _fullRun = true;
        try
        {
            var result = await RunAsync(cancellationToken);
            if (result.Error is null)
            {
                pictures?.Start(); // beside the sync: nothing waits for them
            }

            return result;
        }
        finally
        {
            _fullRun = false;
            _gate.Release();
        }
    }

    /// <summary>Only the upload, right after a save (docs/SPRINT-20.md).</summary>
    /// <param name="retryNow">Don't wait for the next try of records that failed: the server has just answered.</param>
    public async Task<SyncRunResult> PushAsync(bool retryNow, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (await vault.GetAsync(cancellationToken) is not { } credential)
            {
                return new SyncRunResult(0, 0, 0, null);
            }

            await using var scope = scopes.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            if (await sp.GetRequiredService<DeviceAccessState>().GetRevokedAtAsync(cancellationToken) is not null)
            {
                return new SyncRunResult(0, 0, 0, null);
            }

            var (result, stopped) = await UploadAsync(sp, credential.DeviceId, retryNow, cancellationToken);
            if (!stopped && result.Pushed + result.Rejected > 0)
            {
                await RecordAsync(sp, AppSettingKeys.SyncLastSuccessAt, Now(), cancellationToken);
                await RecordAsync(sp, AppSettingKeys.SyncLastError, string.Empty, cancellationToken);
            }

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Only the download of what the server said is new, until everything is here.</summary>
    /// <returns>Why it stopped, or null when done.</returns>
    public async Task<string?> PullChangesAsync(bool stock, bool other, CancellationToken cancellationToken = default)
    {
        var pictureNews = other;
        while (stock || other)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var sp = scope.ServiceProvider;
                if (await vault.GetAsync(cancellationToken) is not { } credential
                    || await sp.GetRequiredService<IDeviceRepository>().GetAsync(credential.DeviceId, cancellationToken) is not { } self)
                {
                    return null;
                }

                var (_, more, error) = await PullAsync(sp, self, other, cancellationToken);
                if (error is not null)
                {
                    return error;
                }

                (stock, other) = more;
            }
            finally
            {
                _gate.Release(); // a waiting upload goes first
            }
        }

        if (pictureNews)
        {
            pictures?.Start();
        }

        return null;
    }

    /// <summary>Products first, so stock changes find theirs; the stock always follows, because some may have waited for a product.</summary>
    private async Task<(int Pulled, (bool Stock, bool Other) More, string? Error)> PullAsync(IServiceProvider sp, Domain.Devices.Device self, bool other,
        CancellationToken ct)
    {
        var pulled = 0;
        var moreOther = false;
        if (other)
        {
            var (count, error) = await SyncPullRunner.RunAsync(scopes, sp.GetRequiredService<ICloudSyncApi>(), self.TenantId, clock.UtcNow, ct);
            pulled += count;
            moreOther = count >= SyncPullRunner.PageSize * SyncPullRunner.MaxPagesPerRun;
            if (error is null && sp.GetService<ICloudTransferApi>() is { } transfers)
            {
                (count, error) = await SyncPullRunner.RunTransfersAsync(scopes, transfers, self.TenantId, clock.UtcNow, ct);
                pulled += count;
            }

            if (error is null && sp.GetService<ICloudGadgetApi>() is { } gadgets)
            {
                (count, error) = await SyncPullRunner.RunStoreAsync(scopes, gadgets, self.TenantId, clock.UtcNow, ct);
                pulled += count;
            }

            if (error is not null)
            {
                return (pulled, default, error);
            }
        }

        var moreStock = false;
        if (self.BranchId is { } branchId && sp.GetService<ICloudStockApi>() is { } api)
        {
            (var count, moreStock, var error) = await SharedStockRunner.RunAsync(scopes, api, self.TenantId, branchId, clock, stockState, ct);
            pulled += count;
            if (error is null && !moreStock)
            {
                moreStock = await SharedStockRunner.CheckAsync(scopes, api, branchId, clock, ct);
            }

            if (error is not null)
            {
                return (pulled, default, error);
            }
        }

        return (pulled, (moreStock, moreOther), null);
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
        if (await sp.GetRequiredService<DeviceAccessState>().GetRevokedAtAsync(ct) is not null)
        {
            return new SyncRunResult(0, 0, 0, "The cloud no longer accepts this device. The owner can reconnect it in App settings › Cloud account.");
        }

        await RecordAsync(sp, AppSettingKeys.SyncLastAttemptAt, Now(), ct);
        await RenewLicenceAsync(sp, credential.DeviceId, ct);
        await TerminalState.EnqueueIfChangedAsync(sp, credential.DeviceId, ct);
        await sp.GetRequiredService<CounterSettingsSync>().EnqueueIfChangedAsync(credential.DeviceId, ct);
        var (result, stopped) = await UploadAsync(sp, credential.DeviceId, retryNow: false, ct);
        var (pushed, rejected) = (result.Pushed, result.Rejected);
        if (stopped)
        {
            return result;
        }

        // Step 3: after a clean upload, download what changed on the server (products, prices, stock …).
        var pulled = 0;
        if (await sp.GetRequiredService<IDeviceRepository>().GetAsync(credential.DeviceId, ct) is { } self)
        {
            (pulled, _, var pullError) = await PullAsync(sp, self, other: true, ct);
            if (pullError is not null)
            {
                await RecordAsync(sp, AppSettingKeys.SyncLastError, pullError, ct);
                return new SyncRunResult(pushed, rejected, pulled, pullError);
            }
        }

        await NoteBackOnlineAsync(sp, ct);
        await RecordAsync(sp, AppSettingKeys.SyncLastSuccessAt, Now(), ct);
        await RecordAsync(sp, AppSettingKeys.SyncLastError, string.Empty, ct);
        await ReportProblemsAsync(sp, ct);
        await DeviceLogRunner.RunAsync(sp, keys, credential.DeviceId, clock.UtcNow, ct);
        return new SyncRunResult(pushed, rejected, pulled, null);
    }

    /// <returns>Stopped = something has to wait for its next try, so nothing after it was sent.</returns>
    private async Task<(SyncRunResult Result, bool Stopped)> UploadAsync(IServiceProvider sp, Guid deviceId, bool retryNow, CancellationToken ct)
    {
        var outbox = sp.GetRequiredService<IOutboxSender>();
        var api = sp.GetRequiredService<ICloudSyncApi>(); // typed HTTP client: resolved per run, never held by this singleton
        var appVersion = (await sp.GetRequiredService<IDeviceRepository>().GetAsync(deviceId, ct))?.AppVersion;
        int pushed = 0, rejected = 0;
        for (var i = 0; i < MaxBatchesPerRun; i++)
        {
            var batch = await outbox.NextBatchAsync(BatchSize, ct);
            if (batch.Count == 0)
            {
                break;
            }

            if (batch[0].NextAttemptAt is { } wait && wait > clock.UtcNow && !retryNow)
            {
                // Keep the order: the oldest rows are waiting for their next try.
                return (new SyncRunResult(pushed, rejected, 0, await ReadAsync(sp, AppSettingKeys.SyncLastError, ct)), true);
            }

            var request = new PushBatchRequest(Guid.CreateVersion7(), deviceId, batch.Select(ToDto).ToList(), appVersion);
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
                return (new SyncRunResult(pushed, rejected, 0, ex.Message), true);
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
                return (new SyncRunResult(pushed, rejected, 0, missing), true);
            }

            if (batch.Count < BatchSize)
            {
                break;
            }
        }

        return (new SyncRunResult(pushed, rejected, 0, null), false);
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

    /// <summary>One line in the audit trail after a time without the cloud, for the owner's Logs page. Short gaps are not noted.</summary>
    private async Task NoteBackOnlineAsync(IServiceProvider sp, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(await ReadAsync(sp, AppSettingKeys.SyncLastError, ct))
            || !DateTimeOffset.TryParse(await ReadAsync(sp, AppSettingKeys.SyncLastSuccessAt, ct), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var last)
            || clock.UtcNow - last < NotedGap
            || await sp.GetRequiredService<DeviceContextReader>().GetAsync(ct) is not { } context)
        {
            return;
        }

        var audit = sp.GetRequiredService<IAuditLog>();
        await sp.GetRequiredService<IUnitOfWork>().ExecuteLowAsync(c => audit.AppendAsync(new AuditEntry("sync.back_online", "device", context.DeviceId,
            context.TenantId, context.BranchId, context.DeviceId, NewValues: AuditJson.Of(new { since = last })), c), ct);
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
        return sp.GetRequiredService<IUnitOfWork>().ExecuteLowAsync(c => settings.SetAsync(key, value, c), ct);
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

/// <summary>Device side: the Sync screen (App settings › Sync) and the "not synced" warning.</summary>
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
