using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using UniversalPOS.Application.Devices;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Security;

namespace UniversalPOS.Api.Tests;

/// <summary>Sprint 11 Step 2: plans, their limits and the signed device licence.</summary>
[Collection(ApiCollection.Name)]
public sealed class PlanTests(ApiFactory factory)
{
    private static string NewHardware() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    private static LicencePayload Read(SignedLicence licence)
    {
        new EcdsaDeviceSignatureVerifier().Verify(licence.PublicKey, LicenceSigning.Bytes(licence.Payload), licence.Signature).ShouldBeTrue();
        return JsonSerializer.Deserialize<LicencePayload>(licence.Payload, JsonSerializerOptions.Web)!;
    }

    private async Task<LicencePayload> LicenceAsync(string accessToken)
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return Read((await client.GetFromJsonAsync<SignedLicence>("/api/devices/licence"))!);
    }

    private async Task SqlAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task A_business_the_server_owner_links_is_unlimited()
    {
        using var device = new TestDevice(factory);
        var enrolled = await device.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), TestDevice.NewBusiness());

        var licence = Read(enrolled.Licence!);
        licence.PlanCode.ShouldBe("UNLIMITED");
        licence.DeviceId.ShouldBe(device.DeviceId);
        licence.TenantId.ShouldBe(enrolled.TenantId);
        licence.Features.ShouldBe(["*"]);
        licence.EndsAt.ShouldBeNull();
        licence.MaxDevices.ShouldBeNull();
    }

    [Fact]
    public async Task A_trial_starts_when_its_first_device_links_and_takes_no_second_device()
    {
        var code = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness, plan: "trial");
        using var device = new TestDevice(factory) { HardwareHash = NewHardware() };
        var business = TestDevice.NewBusiness();
        var enrolled = await device.EnrolAsync(code, business);

        var licence = await LicenceAsync(enrolled.Tokens.AccessToken);
        licence.PlanName.ShouldBe("Free trial");
        licence.Features.ShouldBeEmpty();
        (licence.MaxStores, licence.MaxDevices, licence.GraceDays, licence.Suspended).ShouldBe((1, 1, 7, false));
        licence.EndsAt!.Value.ShouldBe(DateTimeOffset.UtcNow.AddDays(30), TimeSpan.FromMinutes(1));

        var refused = await Should.ThrowAsync<CloudRequestException>(() =>
            TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, business.TenantCode, "MAIN"));
        refused.ProblemType.ShouldBe(DeviceProblemTypes.PlanLimit);
        refused.Message.ShouldContain("1 device.");
    }

    [Fact]
    public async Task A_join_code_made_before_the_limit_was_reached_does_not_get_around_it()
    {
        using var first = new TestDevice(factory);
        var business = TestDevice.NewBusiness();
        await first.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), business);
        var join = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, business.TenantCode, "MAIN");
        await SqlAsync($"UPDATE platform.accounts SET plan_code = 'TRIAL' WHERE tenant_id = '{business.TenantId}'");

        using var second = new TestDevice(factory);
        (await Should.ThrowAsync<CloudRequestException>(() => second.EnrolAsync(join, null))).ProblemType.ShouldBe(DeviceProblemTypes.PlanLimit);
    }

    [Fact]
    public async Task One_device_gets_one_trial_and_the_refused_code_still_works_elsewhere()
    {
        var hardware = NewHardware();
        using var device = new TestDevice(factory) { HardwareHash = hardware };
        await device.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness, plan: "TRIAL"), TestDevice.NewBusiness());

        var code = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness, plan: "TRIAL");
        using var reinstalled = new TestDevice(factory) { HardwareHash = hardware };
        (await Should.ThrowAsync<CloudRequestException>(() => reinstalled.EnrolAsync(code, TestDevice.NewBusiness())))
            .Message.ShouldContain("already had a free trial");

        using var oldApp = new TestDevice(factory);
        (await Should.ThrowAsync<CloudRequestException>(() => oldApp.EnrolAsync(code, TestDevice.NewBusiness()))).Message.ShouldContain("Update the app");

        using var other = new TestDevice(factory) { HardwareHash = NewHardware() };
        (await other.EnrolAsync(code, TestDevice.NewBusiness())).Licence.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_suspended_or_ended_account_still_gets_its_licence_and_can_upload()
    {
        using var device = new TestDevice(factory) { HardwareHash = NewHardware() };
        var enrolled = await device.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness, plan: "TRIAL"),
            TestDevice.NewBusiness());
        await SqlAsync($"UPDATE platform.accounts SET status = 'Suspended', ends_at = now() - interval '90 days' WHERE tenant_id = '{enrolled.TenantId}'");

        (await LicenceAsync(enrolled.Tokens.AccessToken)).Suspended.ShouldBeTrue();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", enrolled.Tokens.AccessToken);
        using var response = await device.PushAsync(client, new UniversalPOS.Contracts.Sync.PushBatchRequest(Guid.CreateVersion7(), device.DeviceId,
            [new(Guid.CreateVersion7(), "organization.branch.created", "branch", Guid.CreateVersion7(), 1, DateTimeOffset.UtcNow, JsonDocument.Parse("{}").RootElement.Clone())]));
        response.IsSuccessStatusCode.ShouldBeTrue();
    }

    [Fact]
    public async Task There_must_be_such_a_plan() =>
        (await Should.ThrowAsync<CloudRequestException>(() => TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness, plan: "GOLD")))
            .Message.ShouldContain("GOLD");
}
