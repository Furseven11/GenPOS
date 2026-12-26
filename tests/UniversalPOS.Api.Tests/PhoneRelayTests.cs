using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using UniversalPOS.Contracts.SelfOrdering;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Cloud;

namespace UniversalPOS.Api.Tests;

/// <summary>Sprint 19 step 3: what a customer's phone gets through the server, and that only the right till answers.</summary>
[Collection(ApiCollection.Name)]
public sealed class PhoneRelayTests(ApiFactory factory)
{
    private const string Token = "abcdefghjkmn2345";
    private static readonly byte[] Menu = "{\"storeName\":\"Kape\",\"categories\":[]}"u8.ToArray();

    private sealed class Till(ApiFactory factory) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private Task _loop = Task.CompletedTask;

        public TestDevice Device { get; } = new(factory);
        public CloudPhoneMenuClient Client { get; private set; } = null!;
        public List<PhoneCallDto> Heard { get; } = [];
        public string Token { get; set; } = PhoneRelayTests.Token;
        public Func<PhoneCallDto, PhoneAnswerDto> Answer { get; set; } = c => new PhoneAnswerDto(c.Id, 200, "application/json", Menu);

        public async Task<Till> StartAsync(bool answer = true)
        {
            var code = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
            var enrolled = await Device.EnrolAsync(code, TestDevice.NewBusiness());
            var http = factory.CreateClient();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", enrolled.Tokens.AccessToken);
            Client = new CloudPhoneMenuClient(http);
            if (answer)
            {
                _loop = Task.Run(RunAsync);
                await Task.Delay(300);
            }

            return this;
        }

        private async Task RunAsync()
        {
            IReadOnlyList<PhoneAnswerDto> answers = [];
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var calls = (await Client.PollAsync(new TillPollRequest(Token, answers), _stop.Token)).Calls;
                    Heard.AddRange(calls);
                    answers = [.. calls.Select(Answer)];
                }
                catch (UniversalPOS.Application.Devices.CloudRequestException) when (_stop.IsCancellationRequested)
                {
                }
            }
        }

        public string Path => $"/api/m/{Device.DeviceId:N}/{Token}/";

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _loop;
            Device.Dispose();
        }
    }

    private static StringContent Order(string text = "{\"total\":1}") => new(text, Encoding.UTF8, "application/json");

    [Fact]
    public async Task A_phone_gets_the_page_and_its_tills_answers()
    {
        await using var till = await new Till(factory).StartAsync();
        till.Client.LinkFor(till.Device.DeviceId, Token).ShouldEndWith(till.Path);
        using var phone = factory.CreateClient(); // keeps cookies

        var index = await phone.GetAsync(till.Path);
        (await index.Content.ReadAsStringAsync()).ShouldContain("order.js");
        index.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("default-src 'none'");
        index.Headers.GetValues("Set-Cookie").Single().ShouldContain("httponly");
        (await phone.GetAsync(till.Path + "order.js")).Content.Headers.ContentType!.MediaType.ShouldBe("text/javascript");

        var menu = await phone.GetAsync(till.Path + "menu");
        (await menu.Content.ReadAsByteArrayAsync()).ShouldBe(Menu);
        using var again = new HttpRequestMessage(HttpMethod.Get, till.Path + "menu");
        again.Headers.IfNoneMatch.Add(menu.Headers.ETag!);
        (await phone.SendAsync(again)).StatusCode.ShouldBe(HttpStatusCode.NotModified);
        till.Heard.Count(c => c.Path == "menu").ShouldBe(1); // the till hears it once in ten seconds

        till.Answer = c => new PhoneAnswerDto(c.Id, 409, "application/json", "{\"code\":\"busy\"}"u8.ToArray());
        var sent = await phone.PostAsync(till.Path + "orders", Order());
        (sent.StatusCode, (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()).ShouldBe((HttpStatusCode.Conflict, "busy"));
        using var other = factory.CreateClient();
        await other.GetAsync(till.Path);
        await other.PostAsync(till.Path + "orders", Order());
        var orders = till.Heard.Where(c => c.Path == "orders").ToList();
        Encoding.UTF8.GetString(orders[0].Body!).ShouldBe("{\"total\":1}");
        orders.Select(o => o.Phone).Distinct().Count().ShouldBe(2); // the till can tell phones apart

        // Whatever a till sends, the server's own address never shows it as a page.
        till.Answer = c => new PhoneAnswerDto(c.Id, 200, "text/html", "<script>alert(1)</script>"u8.ToArray());
        var bad = await phone.GetAsync(till.Path + "photo/x.jpg");
        bad.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        bad.Headers.GetValues("X-Content-Type-Options").Single().ShouldBe("nosniff");
    }

    [Fact]
    public async Task Only_the_right_code_reaches_a_till_and_other_tills_never_hear_it()
    {
        await using var mine = await new Till(factory).StartAsync();
        await using var other = await new Till(factory).StartAsync();
        using var phone = factory.CreateClient();
        var wrong = mine.Path.Replace(Token, "zzzzzzzzzzzzzzzz", StringComparison.Ordinal);

        (await phone.GetAsync(wrong)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await phone.GetAsync(wrong + "menu")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await phone.PostAsync(wrong + "orders", Order())).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await phone.GetAsync($"/api/m/{Guid.NewGuid():N}/{Token}/menu")).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await phone.GetAsync(mine.Path + "settings")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await phone.PostAsync(mine.Path + "menu", Order())).IsSuccessStatusCode.ShouldBeFalse();
        (await phone.PostAsync(mine.Path + "orders", Order(new string('x', 70_000)))).StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        mine.Heard.ShouldBeEmpty();

        (await phone.PostAsync(mine.Path + "orders", Order())).StatusCode.ShouldBe(HttpStatusCode.OK);
        mine.Heard.Count.ShouldBe(1);
        other.Heard.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_till_needs_its_token_and_can_not_answer_for_another()
    {
        using var stranger = factory.CreateClient();
        (await stranger.PostAsJsonAsync("/api/selforder/till", new TillPollRequest(Token, []))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        await using var till = await new Till(factory).StartAsync(answer: false);
        await using var evil = await new Till(factory).StartAsync();
        using var phone = factory.CreateClient();
        var poll = till.Client.PollAsync(new TillPollRequest(Token, []));
        await Task.Delay(300);
        var ask = phone.PostAsync(till.Path + "orders", Order());
        var call = (await poll).Calls.ShouldHaveSingleItem();
        _ = evil.Client.PollAsync(new TillPollRequest(Token, [new PhoneAnswerDto(call.Id, 200, "application/json", "{\"code\":\"FAKE\"}"u8.ToArray())]));
        await Task.Delay(300);
        ask.IsCompleted.ShouldBeFalse();
        _ = till.Client.PollAsync(new TillPollRequest(Token, [new PhoneAnswerDto(call.Id, 200, "application/json", "{\"code\":\"Q1\"}"u8.ToArray())]));
        (await (await ask).Content.ReadAsStringAsync()).ShouldContain("Q1");
        (await stranger.PostAsJsonAsync("/api/selforder/till", new TillPollRequest("short", []))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
