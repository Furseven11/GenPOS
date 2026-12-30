using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Sprint 10 Step 1: the device's upload against the real SQLite outbox, with a fake cloud.</summary>
public sealed class SyncPushPersistenceTests : IAsyncLifetime
{
    private readonly FakeSyncCloud _cloud = new();
    private readonly MovableClock _clock = new(new DateTimeOffset(2026, 12, 22, 1, 0, 0, TimeSpan.Zero));
    private LocalDatabase _db = null!;

    public async Task InitializeAsync() => _db = await LocalDatabase.CreateAsync(configure: s =>
    {
        s.Replace(ServiceDescriptor.Singleton<IClock>(_clock));
        s.Replace(ServiceDescriptor.Transient<ICloudSyncApi>(_ => _cloud));
    });

    public async Task DisposeAsync() => await _db.DisposeAsync();

    private async Task LinkAsync()
    {
        var business = await _db.CreateBusinessAsync();
        await _db.Services.GetRequiredService<IDeviceKeyStore>().CreateKeyAsync();
        await _db.Services.GetRequiredService<IDeviceCredentialVault>()
            .SaveAsync(new StoredDeviceCredential(business.DeviceId, "refresh", _clock.UtcNow.AddDays(30)));
    }

    private async Task<SyncStatusView> StatusAsync()
    {
        await using var scope = _db.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin);
        return await scope.ServiceProvider.GetRequiredService<SyncStatusHandler>().GetAsync();
    }

    [Fact]
    public async Task Upload_is_signed_in_order_waits_after_a_failure_and_never_sends_a_row_twice()
    {
        await LinkAsync();
        var sync = _db.Services.GetRequiredService<ISyncService>();
        var total = (await StatusAsync()).Pending;
        total.ShouldBeGreaterThan(SyncPushService.BatchSize); // the new business's history needs several batches

        // The cloud is down: the first batch waits 30 s and nothing newer jumps ahead.
        _cloud.Down = true;
        var failed = await sync.SyncNowAsync();
        failed.Error.ShouldNotBeNull();
        _cloud.Batches.Count.ShouldBe(1);
        (await sync.SyncNowAsync()).Pushed.ShouldBe(0);
        _cloud.Batches.Count.ShouldBe(1); // still waiting
        var waiting = await StatusAsync();
        waiting.LastError.ShouldNotBeNull();
        total++; // the counter's own settings, put in line by the first upload (docs/SPRINT-40.md)
        waiting.Pending.ShouldBe(total);

        // Back up after the wait: everything goes, oldest first, each batch signed by the device key.
        _cloud.Down = false;
        _clock.Advance(SyncPushService.Backoff(0) + TimeSpan.FromSeconds(1));
        var run = await sync.SyncNowAsync();
        run.Error.ShouldBeNull();
        run.Pushed.ShouldBe(total);
        var sent = _cloud.Batches.Skip(1).SelectMany(b => b.Request.Events).ToList();
        sent.Select(e => e.EventId).Distinct().Count().ShouldBe(total);
        sent.Select(e => e.OccurredAt).ShouldBeInOrder();
        _cloud.Batches.Skip(1).ShouldAllBe(b => b.Signed);
        (await sync.SyncNowAsync()).Pushed.ShouldBe(0);

        var done = await StatusAsync();
        done.Pending.ShouldBe(0);
        done.LastError.ShouldBeNull();
        done.LastSuccessAt.ShouldBe(_clock.UtcNow);
        (await _db.WithDbAsync(db => Task.FromResult(db.SyncOutbox.Count(o => o.SyncStatus == OutboxStatus.Acked)))).ShouldBe(total);
    }

    [Fact]
    public async Task A_refused_record_is_kept_as_rejected_and_the_rest_go_through()
    {
        await LinkAsync();
        var refuse = await _db.WithDbAsync(db => Task.FromResult(db.SyncOutbox.OrderBy(o => o.OccurredAt).Skip(3).First().EventId));
        _cloud.Refuse.Add(refuse);

        var run = await _db.Services.GetRequiredService<ISyncService>().SyncNowAsync();

        run.Rejected.ShouldBe(1);
        var status = await StatusAsync();
        status.Pending.ShouldBe(0);
        status.Rejected.ShouldBe(1);
        status.LastRejectError.ShouldBe("refused in test");
        (await _db.WithDbAsync(db => Task.FromResult(db.SyncOutbox.Single(o => o.EventId == refuse).SyncStatus))).ShouldBe(OutboxStatus.Rejected);
    }

    [Fact]
    public async Task Not_synced_warning_shows_after_the_chosen_hours_with_records_waiting()
    {
        await LinkAsync();
        await _db.WithDbAsync(async db =>
        {
            db.AppSettings.Add(new AppSetting { Key = Application.Abstractions.Persistence.AppSettingKeys.CloudLinkedAt,
                Value = _clock.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture), UpdatedAt = _clock.UtcNow });
            return await db.SaveChangesAsync();
        });
        (await StatusAsync()).ShowWarning.ShouldBeFalse();

        _clock.Advance(TimeSpan.FromHours(25));
        var late = await StatusAsync();
        late.WarnAfterHours.ShouldBe(24);
        late.ShowWarning.ShouldBeTrue();

        await using (var scope = _db.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin);
            await scope.ServiceProvider.GetRequiredService<SyncStatusHandler>().SetWarningAsync(new SetSyncWarningCommand(48));
        }

        (await StatusAsync()).ShowWarning.ShouldBeFalse();
    }

    private sealed class MovableClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; private set; } = now;

        public void Advance(TimeSpan by) => UtcNow += by;
    }

    private sealed class FakeSyncCloud : ICloudSyncApi
    {
        private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

        public bool Down { get; set; }

        public HashSet<Guid> Refuse { get; } = [];

        public List<(PushBatchRequest Request, bool Signed)> Batches { get; } = [];

        /// <summary>The server's master store for the download (Step 3), in sequence order.</summary>
        public List<SyncChangeDto> Master { get; } = [];

        public Task<PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default)
        {
            if (Down)
            {
                throw new CloudRequestException("The cloud could not be reached.", new HttpRequestException("down"));
            }

            var page = Master.Where(m => m.Sequence > after).OrderBy(m => m.Sequence).Take(max + 1).ToList();
            var take = page.Take(max).ToList();
            return Task.FromResult(new PullResponse("master", take.Count == 0 ? after : take[^1].Sequence, page.Count > max, take));
        }

        public Task<PushBatchResponse> PushAsync(byte[] body, string signatureBase64, CancellationToken cancellationToken = default)
        {
            var request = System.Text.Json.JsonSerializer.Deserialize<PushBatchRequest>(body, Json)!;
            Batches.Add((request, !string.IsNullOrEmpty(signatureBase64)));
            if (Down)
            {
                throw new CloudRequestException("The cloud could not be reached.", new HttpRequestException("down"));
            }

            return Task.FromResult(new PushBatchResponse(request.BatchId, DateTimeOffset.UtcNow, request.Events
                .Select(e => Refuse.Contains(e.EventId)
                    ? new SyncEventAck(e.EventId, SyncAckStatus.Rejected, "refused in test")
                    : new SyncEventAck(e.EventId, SyncAckStatus.Accepted, null))
                .ToList()));
        }
    }
}
