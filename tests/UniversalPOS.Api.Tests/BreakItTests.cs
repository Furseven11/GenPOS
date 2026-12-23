using System.Net;
using System.Net.Http.Headers;
using System.Text;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Api.Tests;

/// <summary>Sprint 18: requests that no real device sends. The answer is a clear refusal, never a server error.</summary>
[Collection(ApiCollection.Name)]
public sealed class BreakItTests(ApiFactory factory)
{
    [Fact]
    public async Task Nonsense_from_a_stranger_is_refused()
    {
        using var client = factory.CreateClient();
        var id = Guid.NewGuid();
        string[] bodies =
        [
            "", "null", "[]", "{}", "\"x\"", "{\"deviceId\":\"nope\"}", "{\"deviceId\":null}", $"{{\"deviceId\":\"{id}\",\"refreshToken\":\"a\\u0000b\",\"nonce\":\"\\u0000\",\"signature\":\"\\u0000\"}}",
            $"{{\"activationCode\":\"\\u0000\",\"publicKey\":\"x\",\"signature\":\"x\",\"device\":{{\"deviceId\":\"{id}\",\"name\":\"\\u0000\"}}}}",
            $"{{\"activationCode\":\"AAAA-BBBB-CCCC\",\"publicKey\":\"\\u0000\",\"signature\":\"***\",\"device\":{{\"deviceId\":\"{id}\"}}}}",
            new string('[', 5000), "{\"activationCode\":" + new string('9', 400) + "}",
        ];
        var failed = new List<string>();
        foreach (var path in new[] { "/api/devices/enrol", "/api/devices/token", "/api/devices/token/nonce", "/api/sync/push" })
        {
            foreach (var body in bodies)
            {
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                using var answer = await client.PostAsync(new Uri(path, UriKind.Relative), content);
                if ((int)answer.StatusCode is < 400 or >= 500)
                {
                    failed.Add($"{(int)answer.StatusCode} {path} {body[..Math.Min(80, body.Length)]}");
                }
            }
        }

        failed.ShouldBeEmpty();
    }

    [Fact]
    public async Task Nonsense_from_an_enrolled_device_is_refused_or_answered()
    {
        using var device = new TestDevice(factory);
        var enrolled = await device.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), TestDevice.NewBusiness());
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", enrolled.Tokens.AccessToken);
        var failed = new List<string>();
        foreach (var path in new[]
                 {
                     "/api/sync/pull?after=-1&max=-5", "/api/sync/pull?after=9223372036854775807&max=2147483647", "/api/sync/pull?after=x", "/api/sync/pull/transfers?after=-1&max=0",
                     "/api/sync/pull/store?after=-1&max=0", "/api/sync/serials?serial=%00", "/api/sync/serials", "/api/sync/serials?serial=" + new string('x', 3000), "/api/sync/transfers/nope",
                 })
        {
            using var answer = await client.GetAsync(new Uri(path, UriKind.Relative));
            Check(answer, path);
        }

        foreach (var payload in new[] { "{\"name\":\"a\\u0000b\"}", "{}", "{\"name\":null}", "{\"amount\":1e400}", "{\"a\":" + new string('[', 40) + new string(']', 40) + "}" })
        {
            using var doc = System.Text.Json.JsonDocument.Parse(payload);
            var batch = new PushBatchRequest(Guid.CreateVersion7(), device.DeviceId,
                [new SyncEventDto(Guid.CreateVersion7(), "sales.sale\0completed", "sale", Guid.CreateVersion7(), 1, DateTimeOffset.UtcNow, doc.RootElement.Clone()),
                 new SyncEventDto(Guid.CreateVersion7(), "sales.sale.completed", "sale", Guid.CreateVersion7(), 1, DateTimeOffset.MaxValue, doc.RootElement.Clone())], "1\0");
            using var both = await device.PushAsync(client, batch);
            Check(both, "both " + payload);
            using var second = await device.PushAsync(client, batch with { Events = [batch.Events[1]] });
            Check(second, "payload " + payload);
        }

        failed.ShouldBeEmpty();

        void Check(HttpResponseMessage answer, string what)
        {
            if (answer.StatusCode >= HttpStatusCode.InternalServerError)
            {
                failed.Add($"{(int)answer.StatusCode} {what[..Math.Min(what.Length, 90)]}");
            }
        }
    }
}
