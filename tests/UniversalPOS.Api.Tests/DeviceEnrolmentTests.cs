using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using UniversalPOS.Application.Devices;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class DeviceEnrolmentTests(ApiFactory factory)
{
    private static PushBatchRequest Batch(Guid deviceId) => new(Guid.CreateVersion7(), deviceId,
    [
        new SyncEventDto(Guid.CreateVersion7(), "organization.branch.created", "branch", Guid.CreateVersion7(), 1, DateTimeOffset.UtcNow,
            JsonDocument.Parse("{}").RootElement.Clone()),
    ]);

    private async Task<HttpStatusCode> PushAsync(string accessToken, TestDevice device)
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await device.PushAsync(client, Batch(device.DeviceId));
        return response.StatusCode;
    }

    private async Task ExecuteSqlAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Offline_business_links_with_a_code_then_pushes_refreshes_and_is_revoked()
    {
        using var device = new TestDevice(factory);
        var business = TestDevice.NewBusiness();
        var code = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);

        var enrolled = await device.EnrolAsync(code, business);

        enrolled.TenantId.ShouldBe(business.TenantId);
        enrolled.BranchId.ShouldBe(business.BranchId);
        enrolled.DeviceId.ShouldBe(device.DeviceId);
        (enrolled.Tokens.AccessTokenExpiresAt - DateTimeOffset.UtcNow).ShouldBeLessThanOrEqualTo(TimeSpan.FromMinutes(15));
        (await PushAsync(enrolled.Tokens.AccessToken, device)).ShouldBe(HttpStatusCode.OK);

        var status = await device.Api.GetStatusAsync(enrolled.Tokens.AccessToken);
        status.TenantId.ShouldBe(business.TenantId);

        // Refresh rotates the refresh token.
        var refreshed = await device.RefreshAsync(enrolled.Tokens.RefreshToken);
        refreshed.RefreshToken.ShouldNotBe(enrolled.Tokens.RefreshToken);
        (await PushAsync(refreshed.AccessToken, device)).ShouldBe(HttpStatusCode.OK);

        // Revocation: the still-unexpired access token and the refresh token stop working at once.
        await using (var scope = factory.SupportScope())
        {
            await scope.ServiceProvider.GetRequiredService<RevokeDeviceHandler>().HandleAsync(device.DeviceId, "lost");
        }

        (await PushAsync(refreshed.AccessToken, device)).ShouldBe(HttpStatusCode.Unauthorized);
        var ex = await Should.ThrowAsync<CloudRequestException>(() => device.RefreshAsync(refreshed.RefreshToken));
        ex.ProblemType.ShouldBe(DeviceProblemTypes.DeviceRevoked);
    }

    [Fact]
    public async Task Activation_code_works_only_once()
    {
        var code = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        using var first = new TestDevice(factory);
        await first.EnrolAsync(code, TestDevice.NewBusiness());

        using var second = new TestDevice(factory);
        var ex = await Should.ThrowAsync<CloudRequestException>(() => second.EnrolAsync(code, TestDevice.NewBusiness()));
        ex.ProblemType.ShouldBe(DeviceProblemTypes.CodeInvalid);
        ex.StatusCode.ShouldBe(400);
    }

    [Fact]
    public async Task Expired_code_is_refused()
    {
        var code = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        await ExecuteSqlAsync($"UPDATE identity.activation_codes SET expires_at = now() - interval '1 minute', " +
                              $"created_at = now() - interval '2 days' WHERE code_hash = '{CloudSecrets.Hash(DeviceSigning.NormalizeCode(code))}'");
        using var device = new TestDevice(factory);
        var ex = await Should.ThrowAsync<CloudRequestException>(() => device.EnrolAsync(code, TestDevice.NewBusiness()));
        ex.ProblemType.ShouldBe(DeviceProblemTypes.CodeExpired);
    }

    [Fact]
    public async Task Unknown_code_is_refused() =>
        (await Should.ThrowAsync<CloudRequestException>(async () =>
        {
            using var device = new TestDevice(factory);
            await device.EnrolAsync("AAAA-BBBB-CCCC", TestDevice.NewBusiness());
        })).ProblemType.ShouldBe(DeviceProblemTypes.CodeInvalid);

    [Fact]
    public async Task Enrolment_with_a_bad_signature_is_refused_and_the_code_stays_usable()
    {
        var code = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        using var device = new TestDevice(factory);
        var request = await device.SignedRequestAsync(code, TestDevice.NewBusiness());
        var tampered = request with { Device = request.Device with { DeviceName = "Evil" } };

        var ex = await Should.ThrowAsync<CloudRequestException>(() => device.Api.EnrolAsync(tampered));
        ex.ProblemType.ShouldBe(DeviceProblemTypes.SignatureInvalid);

        (await device.Api.EnrolAsync(request)).DeviceId.ShouldBe(device.DeviceId);
    }

    [Fact]
    public async Task Reused_refresh_token_revokes_the_whole_family()
    {
        using var device = new TestDevice(factory);
        var enrolled = await device.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), TestDevice.NewBusiness());
        var second = await device.RefreshAsync(enrolled.Tokens.RefreshToken);
        var third = await device.RefreshAsync(second.RefreshToken);

        // The first refresh token comes back although the device already moved on: someone copied it.
        var reuse = await Should.ThrowAsync<CloudRequestException>(() => device.RefreshAsync(enrolled.Tokens.RefreshToken));
        reuse.ProblemType.ShouldBe(DeviceProblemTypes.TokenReuse);

        // The legitimate newest token is now dead too.
        var after = await Should.ThrowAsync<CloudRequestException>(() => device.RefreshAsync(third.RefreshToken));
        after.ProblemType.ShouldBe(DeviceProblemTypes.TokenReuse);
    }

    [Fact]
    public async Task A_device_that_never_got_the_answer_to_its_refresh_can_ask_again()
    {
        using var device = new TestDevice(factory);
        var enrolled = await device.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), TestDevice.NewBusiness());
        var lost = await device.RefreshAsync(enrolled.Tokens.RefreshToken); // the answer is lost on the way
        await device.RefreshAsync(enrolled.Tokens.RefreshToken); // lost again
        var received = await device.RefreshAsync(enrolled.Tokens.RefreshToken);

        var next = await device.RefreshAsync(received.RefreshToken);
        next.RefreshToken.ShouldNotBe(received.RefreshToken);

        // The token that went missing never works, and trying it ends the sign-in.
        (await Should.ThrowAsync<CloudRequestException>(() => device.RefreshAsync(lost.RefreshToken))).ProblemType.ShouldBe(DeviceProblemTypes.TokenReuse);
    }

    [Fact]
    public async Task Refresh_needs_a_signature_from_the_enrolled_key()
    {
        using var device = new TestDevice(factory);
        var enrolled = await device.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), TestDevice.NewBusiness());

        // A stolen refresh token without the device's private key is useless.
        using var thief = new UniversalPOS.Infrastructure.Security.SoftwareDeviceKeyStore();
        await thief.CreateKeyAsync();
        var nonce = await device.Api.GetNonceAsync(device.DeviceId);
        var signature = await thief.SignAsync(DeviceSigning.RefreshPayload(device.DeviceId, nonce.Nonce));
        var ex = await Should.ThrowAsync<CloudRequestException>(() => device.Api.RefreshAsync(
            new RefreshTokenRequest(device.DeviceId, enrolled.Tokens.RefreshToken, nonce.Nonce, Convert.ToBase64String(signature))));
        ex.ProblemType.ShouldBe(DeviceProblemTypes.SignatureInvalid);

        // A nonce can be used only once.
        var good = await device.Keys.SignAsync(DeviceSigning.RefreshPayload(device.DeviceId, nonce.Nonce));
        await device.Api.RefreshAsync(new RefreshTokenRequest(device.DeviceId, enrolled.Tokens.RefreshToken, nonce.Nonce, Convert.ToBase64String(good)));
        await Should.ThrowAsync<CloudRequestException>(() => device.Api.RefreshAsync(
            new RefreshTokenRequest(device.DeviceId, enrolled.Tokens.RefreshToken, nonce.Nonce, Convert.ToBase64String(good))));
    }

    [Fact]
    public async Task Second_device_joins_the_branch_and_receives_the_business_snapshot()
    {
        var business = TestDevice.NewBusiness();
        using var first = new TestDevice(factory);
        await first.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), business);

        var joinCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, business.TenantCode, "main");
        using var second = new TestDevice(factory);
        var joined = await second.EnrolAsync(joinCode, null);

        joined.TenantId.ShouldBe(business.TenantId);
        joined.BranchId.ShouldBe(business.BranchId);
        joined.Business.TenantCode.ShouldBe(business.TenantCode);
        joined.Business.LegalName.ShouldBe(business.LegalName);
        (await PushAsync(joined.Tokens.AccessToken, second)).ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Code_kind_and_request_must_match()
    {
        var business = TestDevice.NewBusiness();
        using var first = new TestDevice(factory);
        await first.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), business);

        using var a = new TestDevice(factory);
        (await Should.ThrowAsync<CloudRequestException>(() =>
            a.EnrolAsync(TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness).Result, null))).StatusCode.ShouldBe(400);

        using var b = new TestDevice(factory);
        var join = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, business.TenantCode, "MAIN");
        (await Should.ThrowAsync<CloudRequestException>(() => b.EnrolAsync(join, TestDevice.NewBusiness()))).StatusCode.ShouldBe(400);
    }

    [Fact]
    public async Task Business_already_in_the_cloud_or_code_taken_is_a_conflict()
    {
        var business = TestDevice.NewBusiness();
        using var first = new TestDevice(factory);
        await first.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), business);

        using var sameTenant = new TestDevice(factory);
        (await Should.ThrowAsync<CloudRequestException>(() =>
            sameTenant.EnrolAsync(TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness).Result, business))).StatusCode.ShouldBe(409);

        using var sameCode = new TestDevice(factory);
        var other = TestDevice.NewBusiness(business.TenantCode);
        (await Should.ThrowAsync<CloudRequestException>(() =>
            sameCode.EnrolAsync(TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness).Result, other))).StatusCode.ShouldBe(409);
    }

    [Fact]
    public async Task Revoked_device_can_be_enrolled_again_with_a_new_code()
    {
        var business = TestDevice.NewBusiness();
        using var device = new TestDevice(factory);
        await device.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), business);
        await using (var scope = factory.SupportScope())
        {
            await scope.ServiceProvider.GetRequiredService<RevokeDeviceHandler>().HandleAsync(device.DeviceId, "test");
        }

        var join = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, business.TenantCode, "MAIN");
        var again = await device.EnrolAsync(join, null);
        (await PushAsync(again.Tokens.AccessToken, device)).ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Enrolment_is_rate_limited()
    {
        factory.Settings["RateLimits:EnrolPerMinute"] = "2";
        try
        {
            await using var limited = factory.WithWebHostBuilder(_ => { });
            using var client = limited.CreateClient();
            var codes = new List<HttpStatusCode>();
            for (var i = 0; i < 4; i++)
            {
                using var response = await client.PostAsJsonAsync("/api/devices/enrol",
                    new EnrolDeviceRequest("AAAA-BBBB-CCCC", new DeviceInfoDto(Guid.CreateVersion7(), "x", "Android", "1"), null, "x", "x"));
                codes.Add(response.StatusCode);
            }

            codes.ShouldContain(HttpStatusCode.TooManyRequests);
        }
        finally
        {
            factory.Settings.Remove("RateLimits:EnrolPerMinute");
        }
    }
}
