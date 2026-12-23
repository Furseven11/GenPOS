using System.Net;
using System.Text;
using UniversalPOS.Application.Devices;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Infrastructure.Cloud;

namespace UniversalPOS.Infrastructure.Tests.Cloud;

/// <summary>Sprint 18: whatever a network answers, the app gets a message a person can read.</summary>
public sealed class CloudAnswerTests
{
    [Theory]
    [InlineData(200, "<html>Welcome to Mall WiFi</html>", "sign-in page")]
    [InlineData(200, "", "sign-in page")]
    [InlineData(200, "null", "empty answer")]
    [InlineData(502, "<html>Bad gateway</html>", "502")]
    [InlineData(500, "[1,2]", "500")]
    [InlineData(500, "\"x\"", "500")]
    [InlineData(409, "{\"type\":5,\"detail\":{\"a\":1}}", "409")]
    [InlineData(409, "{\"detail\":\"Already used.\"}", "Already used.")]
    public async Task Any_answer_becomes_a_readable_message(int status, string body, string expected)
    {
        using var http = new HttpClient(new Answer((HttpStatusCode)status, body)) { BaseAddress = new Uri("https://cloud.test/") };
        (await Should.ThrowAsync<CloudRequestException>(() => new CloudDeviceClient(http).GetLicenceAsync("t"))).Message.ShouldContain(expected);
        (await Should.ThrowAsync<CloudRequestException>(() => new CloudSyncClient(http).PushAsync([1], "s"))).Message.ShouldContain(expected);
        (await Should.ThrowAsync<CloudRequestException>(() => new CloudCounterClient(http).CountersAsync())).Message.ShouldContain(expected);
        await Should.ThrowAsync<CloudRequestException>(() => new CloudSyncClient(http).PullAsync(0, 10));
    }

    [Fact]
    public void Problem_file_keeps_the_first_twenty_and_survives_damage()
    {
        var path = Path.Combine(Path.GetTempPath(), "upos-problems-" + Guid.NewGuid().ToString("N"), "problems.json");
        try
        {
            var file = new AppProblemFile(path, "0.29.0");
            file.Read().ShouldBeEmpty();
            for (var i = 0; i < 25; i++)
            {
                file.Add(new InvalidOperationException("secret " + i));
            }

            file.Read().Count.ShouldBe(AppProblemDto.MaxPerReport);
            file.Read()[0].ShouldBe(new AppProblemDto("App", "InvalidOperationException", "0.29.0")); // never thrown, so no place
            File.ReadAllText(path).ShouldNotContain("secret");
            file.Remove(19);
            File.AppendAllText(path, "{\"Place\":\"Cut o");
            file.Read().Count.ShouldBe(1);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    private sealed class Answer(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "text/html") });
    }
}
