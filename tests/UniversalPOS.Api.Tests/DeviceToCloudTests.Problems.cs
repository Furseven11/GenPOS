using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Api.Tests;

/// <summary>Sprint 18: errors inside the app reach the provider as names of code, and nothing else.</summary>
public sealed partial class DeviceToCloudTests
{
    [Fact]
    public async Task App_errors_are_told_with_the_next_upload_without_their_message()
    {
        var device = await NewDeviceAsync();
        var business = await In(device, sp => sp.GetRequiredService<CreateLocalBusinessHandler>().HandleAsync(new CreateLocalBusinessCommand(
            $"PR-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}", "Problem Trading", "Problem Mart", "MAIN", "Main Store", null, "Counter 1", DevicePlatform.Windows, "0.29.0",
            new FirstUserInput("owner", "Olivia", "135790", "owner-password-1"))));
        await In(device, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "135790"));
        var log = device.GetRequiredService<IAppProblemLog>();
        await FailAsync(log, "Aling Nena owes 500");
        await FailAsync(log, "Aling Nena owes 500");
        var sync = device.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>();
        await sync.SyncNowAsync();
        log.Read().Count.ShouldBe(2); // not linked yet: they wait

        var linkCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand(linkCode, "owner-password-1")));
        (await sync.SyncNowAsync()).Error.ShouldBeNull();

        log.Read().ShouldBeEmpty();
        (await CountAsync("SELECT count(*) FROM platform.server_errors WHERE source = 'app' AND tenant_id = @id AND place = 'DeviceToCloudTests.FailAsync, app 0.29.0' " +
                          "AND kind = 'FormatException' AND count = 2", business.TenantId)).ShouldBe(1);
        (await CountAsync("SELECT count(*) FROM platform.server_errors WHERE tenant_id = @id", business.TenantId)).ShouldBe(1);
    }

    [Theory]
    [InlineData("Aling Nena owes 500", "FormatException", "0.29.0")]
    [InlineData("SaveSale.Handle", "Format exception: 0917", "0.29.0")]
    [InlineData("SaveSale.Handle", "FormatException", "0.29.0 Nena")]
    public async Task A_report_with_anything_else_than_names_of_code_is_refused(string place, string kind, string version)
    {
        using var device = new TestDevice(factory);
        var enrolled = await device.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), TestDevice.NewBusiness());
        using var client = factory.CreateClient();
        var report = new ReportAppProblemsRequest([new AppProblemDto(place, kind, version)]);
        (await client.PostAsJsonAsync("/api/devices/problems", report)).StatusCode.ShouldBe(System.Net.HttpStatusCode.Unauthorized);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", enrolled.Tokens.AccessToken);
        (await client.PostAsJsonAsync("/api/devices/problems", report)).StatusCode.ShouldBe(System.Net.HttpStatusCode.BadRequest);
        (await client.PostAsync("/api/devices/problems", new StringContent("{\"problems\":[null]}", System.Text.Encoding.UTF8, "application/json"))).StatusCode.ShouldBe(System.Net.HttpStatusCode.BadRequest);
    }

    private static async Task FailAsync(IAppProblemLog log, string typed)
    {
        await Task.Yield();
        try
        {
            _ = int.Parse(typed, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (FormatException ex)
        {
            log.Add(ex);
        }
    }
}
