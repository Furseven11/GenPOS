using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.StoreOrders;
using UniversalPOS.Cloud.Api.StoreOrders;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Domain.StoreOrders;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.StoreOrders;

namespace UniversalPOS.Api.Tests;

/// <summary>QR orders of a Store (docs/SPRINT-48.md) with everything real but Cloudflare: a customer's phone, the API, PostgreSQL and two counters.</summary>
public sealed partial class DeviceToCloudTests
{
    private static readonly Uri OrderAddress = new($"https://{ApiFactory.OrderHost}");

    private HttpClient Phone() => factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = OrderAddress });

    private static async Task<(HttpStatusCode Status, JsonElement Body)> AskAsync(HttpClient phone, string path, object? body = null)
    {
        var reply = body is null ? await phone.GetAsync(path) : await phone.PostAsJsonAsync(path, body);
        var text = await reply.Content.ReadAsStringAsync();
        return (reply.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private static string? Code(JsonElement body) => body.GetProperty("code").GetString();

    private sealed record OpenStore(ServiceProvider Counter, ServiceProvider Other, Guid Tenant, Guid Branch, Guid Product, Guid Unit, string Poster, string Key, int PickUp);

    /// <summary>A business whose branch takes QR orders at its first counter: one item, 10 pieces at 50 pesos, and one poster.</summary>
    private async Task<OpenStore> OpenStoreAsync(string name)
    {
        var (counter, code, ids) = await LinkedBusinessAsync(name);
        var (item, pc) = await NewStockItemAsync(counter, "700001");
        await StockAsync(counter, StockDocumentType.Delivery, item, pc, 10m, 30m);
        await SyncAllAsync(counter);
        var other = await JoinTillAsync(code, "MAIN", "zoe");

        // Around noon at the branch whenever this runs, so there is always a pick-up time today.
        var ahead = 12 - DateTime.UtcNow.Hour;
        var zone = ahead == 0 ? "UTC" : $"Etc/GMT{(ahead > 0 ? "-" : "+")}{Math.Abs(ahead)}";
        await CountAsync($"WITH b AS (UPDATE organization.branches SET time_zone = '{zone}' WHERE id = @id RETURNING 1) SELECT COUNT(*) FROM b", ids.BranchId);
        await CountAsync("WITH d AS (UPDATE identity.devices SET app_version = '0.49.0' WHERE tenant_id = @id RETURNING 1) SELECT COUNT(*) FROM d", ids.TenantId);
        foreach (var device in new[] { counter, other })
        {
            await In(device, sp => sp.GetRequiredService<LocalDbContext>().Branches.ExecuteUpdateAsync(s => s.SetProperty(b => b.TimeZone, zone)));
        }

        await PortalAsync(ids.TenantId, async (sp, owner) =>
        {
            var handler = sp.GetRequiredService<PortalStoreOrdersHandler>();
            var branch = await handler.GetAsync(owner, ids.BranchId);
            await handler.SaveAsync(owner, ids.BranchId, branch.RowVersion, new StoreOrderSettings(true, true, ids.DeviceId, 0, 1439, 60, 30, 15, "0917 000 0000", null));
            await handler.AddPosterAsync(owner, ids.BranchId, Guid.CreateVersion7(), "Door");
            return true;
        });
        var poster = await PortalAsync(ids.TenantId, async (sp, owner) => (await sp.GetRequiredService<PortalStoreOrdersHandler>().GetAsync(owner, ids.BranchId)).Posters.Single().Code);
        await SyncAllAsync(counter, other); // both counters hear which of them gets the orders

        var connection = counter.GetRequiredService<StoreOrderConnection>();
        await connection.RefreshAsync(); // the app does this when it opens
        connection.IsRunning.ShouldBeTrue();
        using var phone = Phone();
        JsonElement info = default;
        for (var i = 0; i < 50 && (info.ValueKind == JsonValueKind.Undefined || info.GetProperty("branches")[0].GetProperty("state").GetString() != "open"); i++)
        {
            await Task.Delay(100);
            info = (await AskAsync(phone, $"/s/{poster}/info")).Body;
        }

        var open = info.GetProperty("branches")[0];
        open.GetProperty("state").GetString().ShouldBe("open");
        return new OpenStore(counter, other, ids.TenantId, ids.BranchId, item, pc, poster, open.GetProperty("key").GetString()!, open.GetProperty("times")[0].GetInt32());
    }

    private static object Order(OpenStore s, int quantity, decimal total, string name = "Ana", string captcha = FakeOrderCheck.Human, Guid? request = null) => new
    {
        captcha,
        order = new { requestId = request ?? Guid.CreateVersion7(), name, mobile = (string?)null, pickUpAt = s.PickUp, total, lines = new[] { new { key = $"{s.Product:N}.{s.Unit:N}", quantity } } },
    };

    [Fact]
    public async Task A_customer_orders_from_a_poster_and_the_counter_holds_it_and_is_paid()
    {
        var s = await OpenStoreAsync("QA");
        using var ana = Phone();
        var store = $"/s/{s.Poster}/{s.Key}/";

        // Without the page's own cookie nothing is sent; the page gives it, and keeps its link to itself.
        Code((await AskAsync(ana, store + "orders", Order(s, 4, 200m))).Body).ShouldBe("page");
        var page = await ana.GetAsync($"/s/{s.Poster}");
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        page.Headers.GetValues("Referrer-Policy").Single().ShouldBe("no-referrer");
        page.Headers.GetValues("Set-Cookie").Single().ShouldStartWith("__Host-phone=");

        var menu = (await AskAsync(ana, store + "items")).Body.GetProperty("items").EnumerateArray().Single();
        (menu.GetProperty("price").GetDecimal(), menu.GetProperty("soldOut").GetBoolean()).ShouldBe((50m, false));

        Code((await AskAsync(ana, store + "orders", Order(s, 4, 200m, captcha: "robot"))).Body).ShouldBe("captcha");
        Code((await AskAsync(ana, store + "orders", Order(s, 4, 100m))).Body).ShouldBe("changed"); // the counter decides the price
        var request = Guid.CreateVersion7();
        var (status, sent) = await AskAsync(ana, store + "orders", Order(s, 4, 200m, request: request));
        status.ShouldBe(HttpStatusCode.OK);
        Code(sent).ShouldBe("Q1");
        var link = sent.GetProperty("link").GetString()!;
        (await AskAsync(ana, store + "orders", Order(s, 4, 200m, request: request))).Body.GetProperty("link").GetString().ShouldBe(link); // sent twice is one order

        // Anyone with the order's link sees its items, never the name; nothing is held yet.
        using var ben = Phone();
        await ben.GetAsync($"/o/{link}");
        var view = (await AskAsync(ben, $"/o/{link}/status")).Body;
        view.GetRawText().ShouldNotContain("Ana");
        (await CountAsync("SELECT COUNT(*) FROM sync.order_holds WHERE tenant_id = @id", s.Tenant)).ShouldBe(0);

        var desk = await In(s.Counter, sp => sp.GetRequiredService<StoreOrderDesk>().OpenOrdersAsync());
        var order = desk.New.ShouldHaveSingleItem();
        await In(s.Counter, sp => sp.GetRequiredService<StoreOrderDesk>().AcceptAsync(order.Id));
        (await AskAsync(ana, $"/o/{link}/status")).Body.GetProperty("canCancel").GetBoolean().ShouldBeTrue(); // the phone that sent it
        (await AskAsync(ben, $"/o/{link}/status")).Body.GetProperty("canCancel").GetBoolean().ShouldBeFalse();
        (await AskAsync(ben, $"/o/{link}/cancel", new { })).Status.ShouldNotBe(HttpStatusCode.OK);

        // The server and the other counter hear of the held pieces.
        for (var i = 0; i < 50 && await CountAsync("SELECT COUNT(*) FROM sync.order_holds WHERE tenant_id = @id", s.Tenant) == 0; i++)
        {
            await Task.Delay(100);
        }

        await SyncAllAsync(s.Other);
        (await In(s.Other, sp => sp.GetRequiredService<TillService>().ListTilesAsync(null, null))).Single(t => t.ProductId == s.Product).OnHandText.ShouldBe("10 PC · 4 held");

        // Paid: the link stops and the stock went down once.
        await In(s.Counter, async sp =>
        {
            await sp.GetRequiredService<ShiftHandler>().OpenAsync(new OpenShiftCommand(1000m));
            var (cart, _, total) = await sp.GetRequiredService<StoreOrderDesk>().OpenInCartAsync(order.Id);
            total.ShouldBe(200m);
            await sp.GetRequiredService<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 200m)]));
        });
        Code((await AskAsync(ana, $"/o/{link}/status")).Body).ShouldBe("done");
        await SyncAllAsync(s.Counter, s.Other);
        (await StockOfAsync(s.Other))[s.Product].OnHand.ShouldBe(6m);
        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE tenant_id = @id AND payload::text LIKE '%\"Ana\"%'", s.Tenant)).ShouldBe(0); // the name never leaves the counter
    }

    [Fact]
    public async Task A_stopped_poster_a_paused_counter_and_a_closed_app_take_no_orders()
    {
        var s = await OpenStoreAsync("QB");
        using var phone = Phone();
        await phone.GetAsync($"/s/{s.Poster}");
        var store = $"/s/{s.Poster}/{s.Key}/";

        await In(s.Counter, sp => sp.GetRequiredService<StoreOrderDesk>().SetPausedAsync(true));
        async Task<string?> StateAsync() => (await AskAsync(phone, $"/s/{s.Poster}/info")).Body.GetProperty("branches")[0].GetProperty("state").GetString();
        for (var i = 0; i < 250 && await StateAsync() == "open"; i++) // at the counter's next question, at most 20 seconds
        {
            await Task.Delay(100);
        }

        (await StateAsync()).ShouldBe("off");
        Code((await AskAsync(phone, store + "orders", Order(s, 1, 50m))).Body).ShouldBe("closed");
        await In(s.Counter, sp => sp.GetRequiredService<StoreOrderDesk>().SetPausedAsync(false));

        await PortalAsync(s.Tenant, async (sp, owner) =>
        {
            var handler = sp.GetRequiredService<PortalStoreOrdersHandler>();
            await handler.SwitchPosterAsync(owner, s.Branch, (await handler.GetAsync(owner, s.Branch)).Posters.Single().Id, false);
            return true;
        });
        Code((await AskAsync(phone, $"/s/{s.Poster}/info")).Body).ShouldBe("off");
        (await AskAsync(phone, store + "orders", Order(s, 1, 50m))).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        Code((await AskAsync(phone, "/s/2222222222222222222222/info")).Body).ShouldBe("off"); // a made-up link looks the same
    }

    [Theory]
    [InlineData("/api/health")]
    [InlineData("/api/sync/push")]
    [InlineData("/openapi/v1.json")]
    [InlineData("/updates/release.json")]
    [InlineData("/login")]
    public async Task The_customers_address_has_only_the_ordering_pages(string path)
    {
        using var phone = Phone();
        (await phone.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await phone.GetAsync("/")).StatusCode.ShouldBe(HttpStatusCode.OK);
        using var pos = factory.CreateClient();
        foreach (var ordering in new[] { "/", "/s/2222222222222222222222", "/S/2222222222222222222222", "/o/2222222222222222222222", "/a/store.js" })
        {
            (await pos.GetAsync(ordering)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public void Too_many_orders_from_one_network_are_refused()
    {
        using var limits = new StoreOrderLimits(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["RateLimits:OrdersPerNetwork"] = "2", ["RateLimits:OrdersPerPoster"] = "1" }).Build());
        limits.MayTry(IPAddress.Parse("2001:db8:1:2::1")).ShouldBeTrue();
        limits.MayTry(IPAddress.Parse("2001:db8:1:2:ffff::9")).ShouldBeTrue();
        limits.MayTry(IPAddress.Parse("2001:db8:1:2:abcd::3")).ShouldBeFalse(); // a whole IPv6 line is one customer
        limits.MayTry(IPAddress.Parse("203.0.113.7")).ShouldBeTrue();
        var (poster, branch) = (Guid.NewGuid(), Guid.NewGuid());
        limits.MaySend(poster, branch).ShouldBeTrue();
        limits.MaySend(poster, branch).ShouldBeFalse();
        limits.MaySend(Guid.NewGuid(), branch).ShouldBeTrue();
    }

    [Theory]
    [InlineData("""{"success":true,"action":"order","hostname":"order.test.example"}""", true)]
    [InlineData("""{"success":false,"action":"order","hostname":"order.test.example"}""", false)]
    [InlineData("""{"success":true,"action":"signup","hostname":"order.test.example"}""", false)]
    [InlineData("""{"success":true,"action":"order","hostname":"example.com"}""", false)]
    [InlineData("nonsense", false)]
    public async Task Only_a_check_made_on_our_page_for_an_order_passes(string answer, bool passes)
    {
        using var http = new HttpClient(new Says(answer));
        var options = new OrderingOptions { Host = ApiFactory.OrderHost, Turnstile = new TurnstileKeys { SiteKey = "a", SecretKey = "b" } };
        (await new OrderHumanCheck(http, options, Microsoft.Extensions.Logging.Abstractions.NullLogger<OrderHumanCheck>.Instance).PassedAsync("token", null, default)).ShouldBe(passes);
        options.Turnstile.SecretKey = string.Empty; // no keys = no orders, whatever anyone says
        (await new OrderHumanCheck(http, options, Microsoft.Extensions.Logging.Abstractions.NullLogger<OrderHumanCheck>.Instance).PassedAsync("token", null, default)).ShouldBeFalse();
    }

    private sealed class Says(string answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(answer, System.Text.Encoding.UTF8, "application/json") });
    }
}
