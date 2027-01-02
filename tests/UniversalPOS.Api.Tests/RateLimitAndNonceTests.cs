using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using UniversalPOS.Domain.Devices;
using Xunit;

namespace UniversalPOS.Api.Tests;

/// <summary>
/// Regression tests for two ordering/device hardening fixes:
/// the API rate limits must group a whole IPv6 /64 (one home line) together, and issuing a device
/// challenge must clear that device's spent and expired challenge rows so the table cannot grow without bound.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class RateLimitAndNonceTests(ApiFactory factory)
{
    // Lets a test present any client address to the rate limiter, the way Cloudflare's forwarded address would arrive.
    private sealed class FakeClientIp : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((c, n) =>
            {
                if (c.Request.Headers["X-Test-Ip"].ToString() is { Length: > 0 } ip)
                {
                    c.Connection.RemoteIpAddress = IPAddress.Parse(ip);
                }

                return n();
            });
            next(app);
        };
    }

    private WebApplicationFactory<Program> WithEnrolLimit(int perMinute) => factory.WithWebHostBuilder(b =>
    {
        b.UseSetting("RateLimits:EnrolPerMinute", perMinute.ToString());
        b.ConfigureServices(s => s.AddSingleton<IStartupFilter, FakeClientIp>());
    });

    private static async Task<HttpResponseMessage> EnrolFrom(HttpClient client, string ip)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/devices/enrol");
        request.Headers.Add("X-Test-Ip", ip);
        // A deliberately invalid body: we only care about the rate-limit decision, which runs before the body is read.
        request.Content = JsonContent.Create(new { });
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task One_ipv6_line_cannot_slip_past_the_enrol_limit_by_changing_address()
    {
        using var app = WithEnrolLimit(5);
        using var client = app.CreateClient();

        var rejectedInOneLine = 0;
        for (var i = 0; i < 40; i++)
        {
            // Same /64, different address each time: a single home line rotating its IPv6 address.
            var response = await EnrolFrom(client, $"2001:db8:abcd:1234::{i + 1:x}");
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                rejectedInOneLine++;
            }
        }

        Assert.True(rejectedInOneLine > 0, "A single IPv6 /64 rotating its address should still hit the enrol limit.");

        // A genuinely different home line (another /64) is judged on its own and is not blocked by the first line's traffic.
        var otherLine = await EnrolFrom(client, "2001:db8:ffff:0001::1");
        Assert.NotEqual(HttpStatusCode.TooManyRequests, otherLine.StatusCode);
    }

    [Fact]
    public async Task Issuing_a_challenge_clears_this_devices_spent_and_expired_rows()
    {
        using var device = new TestDevice(factory);
        var enrolled = await device.EnrolAsync(
            await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), TestDevice.NewBusiness());

        // First challenge, then spend it by completing a token refresh.
        await device.RefreshAsync(enrolled.Tokens.RefreshToken);
        // A second, fresh challenge left outstanding, then forced to look expired.
        await device.Api.GetNonceAsync(device.DeviceId);
        await ExpireAllNoncesAsync(device.DeviceId);

        var before = await NonceCountAsync(device.DeviceId);
        Assert.True(before >= 1);

        // Issuing the next challenge must prune the spent and expired rows, leaving only the new one.
        await device.Api.GetNonceAsync(device.DeviceId);

        Assert.Equal(1, await NonceCountAsync(device.DeviceId));
    }

    private async Task<long> NonceCountAsync(Guid deviceId)
    {
        await using var db = new NpgsqlConnection(factory.ConnectionString);
        await db.OpenAsync();
        await using var q = new NpgsqlCommand("select count(*) from identity.device_nonces where device_id = @d", db);
        q.Parameters.AddWithValue("d", deviceId);
        return (long)(await q.ExecuteScalarAsync())!;
    }

    private async Task ExpireAllNoncesAsync(Guid deviceId)
    {
        await using var db = new NpgsqlConnection(factory.ConnectionString);
        await db.OpenAsync();
        await using var q = new NpgsqlCommand(
            "update identity.device_nonces set expires_at = now() - interval '1 hour' where device_id = @d", db);
        q.Parameters.AddWithValue("d", deviceId);
        await q.ExecuteNonQueryAsync();
    }
}
