using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Api.Tests;

/// <summary>Sprint 35: a device's audit trail reaches the server once, without what has to stay on the device.</summary>
public sealed partial class DeviceToCloudTests
{
    [Fact]
    public async Task A_devices_log_reaches_the_server_once_and_only_with_known_facts()
    {
        var device = await NewDeviceAsync();
        var business = await In(device, sp => sp.GetRequiredService<CreateLocalBusinessHandler>().HandleAsync(new CreateLocalBusinessCommand(
            $"LG-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}", "Log Trading", "Log Mart", "MAIN", "Main Store", null, "Counter 1", DevicePlatform.Windows, "0.40.0",
            new FirstUserInput("owner", "Olivia", "135790", "owner-password-1"))));
        await Should.ThrowAsync<SignInFailedException>(() => In(device, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "999999")));
        await In(device, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "135790"));

        // A void, with something in it that must stay on the device.
        await In(device, async sp =>
        {
            var context = (await sp.GetRequiredService<DeviceContextReader>().GetAsync())!;
            await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(ct => sp.GetRequiredService<IAuditLog>().AppendAsync(new AuditEntry("sale.voided", "sale",
                Guid.CreateVersion7(), context.TenantId, context.BranchId, context.DeviceId, null, null,
                """{"sale":"000012","total":150.5,"reason":"Wrong \u0000item","customerPhone":"0917 555 1234","lines":[{"sku":"A"}]}"""), ct));
        });
        var linkCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand(linkCode, "owner-password-1")));

        var sync = device.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>();
        (await sync.SyncNowAsync()).Error.ShouldBeNull();
        var filed = await CountAsync("SELECT count(*) FROM reporting.device_log WHERE tenant_id = @id", business.TenantId);
        filed.ShouldBeGreaterThan(3);
        (await CountAsync("SELECT count(*) FROM reporting.device_log WHERE tenant_id = @id AND action = 'session.sign_in_failed' AND kind = 'signin' AND needs_look", business.TenantId)).ShouldBe(1);
        (await CountAsync("SELECT count(*) FROM reporting.device_log WHERE tenant_id = @id AND action = 'sale.voided' AND kind = 'sales' AND needs_look " +
                          "AND facts = '{\"sale\":\"000012\",\"total\":\"150.5\",\"reason\":\"Wrong  item\"}'::jsonb", business.TenantId)).ShouldBe(1);

        // Nothing new: nothing is sent. Sent again from the start (a restored backup): nothing is filed twice.
        (await sync.SyncNowAsync()).Error.ShouldBeNull();
        (await CountAsync("SELECT count(*) FROM reporting.device_log WHERE tenant_id = @id", business.TenantId)).ShouldBe(filed);
        await In(device, sp => sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(ct =>
            sp.GetRequiredService<IAppSettingsRepository>().SetAsync(AppSettingKeys.SyncDeviceLogSent, "0", ct)));
        (await sync.SyncNowAsync()).Error.ShouldBeNull();
        (await CountAsync("SELECT count(*) FROM reporting.device_log WHERE tenant_id = @id", business.TenantId)).ShouldBe(filed);

        // An error inside the app is a line too.
        await FailAsync(device.GetRequiredService<IAppProblemLog>(), "not a number");
        (await sync.SyncNowAsync()).Error.ShouldBeNull();
        (await CountAsync("SELECT count(*) FROM reporting.device_log WHERE tenant_id = @id AND action = 'app.problem' AND needs_look", business.TenantId)).ShouldBe(1);
    }

    [Fact]
    public async Task A_log_without_the_devices_signature_is_refused()
    {
        using var device = new TestDevice(factory);
        var enrolled = await device.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), TestDevice.NewBusiness());
        using var client = factory.CreateClient();
        var log = new DeviceLogRequest([new DeviceLogEntryDto(Guid.CreateVersion7(), 1, DateTimeOffset.UtcNow, "sale.voided", "sale", Guid.CreateVersion7(), null)]);
        (await client.PostAsJsonAsync("/api/sync/logs", log)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", enrolled.Tokens.AccessToken);
        (await client.PostAsJsonAsync("/api/sync/logs", log)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var signed = new HttpRequestMessage(HttpMethod.Post, "/api/sync/logs") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        signed.Headers.Add("X-Upos-Signature", "AAAA");
        (await client.SendAsync(signed)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Nobody_can_change_a_filed_log_line()
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM unnest(ARRAY['tm_api', 'tm_portal', 'tm_support', 'tm_provider', 'tm_visit']) r WHERE " +
            "has_table_privilege(r, 'reporting.device_log', 'UPDATE') OR has_table_privilege(r, 'reporting.device_log', 'DELETE') " +
            "OR (r IN ('tm_provider', 'tm_visit') AND has_table_privilege(r, 'reporting.device_log', 'SELECT'))", conn);
        ((long)(await cmd.ExecuteScalarAsync())!).ShouldBe(0);
    }
}
