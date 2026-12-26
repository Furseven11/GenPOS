using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Security;
using UniversalPOS.SampleStore;

namespace UniversalPOS.Api.Tests;

public sealed partial class DeviceToCloudTests
{
    /// <summary>The Beta app's sample store (docs/BETA.md) linked to the Beta server: a month of records at once.</summary>
    [Fact]
    public async Task The_beta_sample_store_uploads_in_full_and_the_server_takes_every_record()
    {
        var device = await NewDeviceAsync();
        await SampleStoreBuilder.BuildAsync(new SqliteDatabaseOptions { DatabasePath = Path.Combine(_devices[^1].Directory, "universalpos.db") },
            device.GetRequiredService<ILocalKeyStore>(), "Beta phone", DevicePlatform.Android, "0.30.1", DateTimeOffset.UtcNow);
        await In(device, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(SampleStoreBuilder.OwnerUsername, SampleStoreBuilder.Pin));
        var waiting = (await In(device, sp => sp.GetRequiredService<SyncStatusHandler>().GetAsync())).Pending;
        waiting.ShouldBeGreaterThan(1000);

        var code = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand(code, SampleStoreBuilder.Password)));

        var clock = Stopwatch.StartNew();
        var sync = device.GetRequiredService<ISyncService>();
        for (var i = 0; i < 100 && (await In(device, sp => sp.GetRequiredService<SyncStatusHandler>().GetAsync())).Pending > 0; i++)
        {
            (await sync.SyncNowAsync()).Error.ShouldBeNull();
        }

        await ProcessInboxAsync();
        var status = await In(device, sp => sp.GetRequiredService<SyncStatusHandler>().GetAsync());
        status.Pending.ShouldBe(0, $"after {clock.Elapsed}");
        var link = await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync());
        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE tenant_id = @id", link!.TenantId)).ShouldBeGreaterThanOrEqualTo(waiting);
        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE tenant_id = @id AND processing_status <> 'processed'", link.TenantId)).ShouldBe(0);
    }
}
