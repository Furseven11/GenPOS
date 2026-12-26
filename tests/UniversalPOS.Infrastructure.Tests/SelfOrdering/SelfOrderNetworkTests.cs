using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Food.SelfOrdering;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Infrastructure.SelfOrdering;
using UniversalPOS.Infrastructure.Tests.Sqlite;

namespace UniversalPOS.Infrastructure.Tests.SelfOrdering;

/// <summary>Sprint 19 Step 1 over a real connection: page, kiosk gateway, till server and the encrypted database.</summary>
public sealed class SelfOrderNetworkTests : IAsyncLifetime
{
    private LocalDatabase _db = null!;
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false });
    private readonly string _photos = Path.Combine(Path.GetTempPath(), "upos-tests", "photos-" + Guid.NewGuid().ToString("N"));
    private Guid _coffee;

    private SelfOrderServer Server => _db.Services.GetRequiredService<SelfOrderServer>();
    private KioskTillClient Client => _db.Services.GetRequiredService<KioskTillClient>();
    private KioskGateway Gateway => _db.Services.GetRequiredService<KioskGateway>();
    private string Till => $"127.0.0.1:{Server.Port}";

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_photos);
        _db = await LocalDatabase.CreateAsync(configure: s => s.AddUniversalPosSelfOrdering(new SelfOrderServerOptions(0, _photos)));
        await _db.CreateBusinessAsync();
        await DoAsync<SignInHandler>(h => h.SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        await using (var scope = _db.Services.CreateAsyncScope())
        {
            await TestShift.EnsureOpenAsync(scope.ServiceProvider);
        }

        var unit = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "ORDER").Select(u => u.Id).SingleAsync());
        var vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.Vat).Select(t => t.Id).SingleAsync());
        await DoAsync<ProductManagementHandler>(async h =>
            _coffee = await h.CreateAsync(new CreateProductCommand("COFFEE", "Iced coffee", null, ProductType.Menu, unit, vat, null, null, false, null, 80)));
        await DoAsync<StoreModulesHandler>(h => h.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, false, true, false))));
        await DoAsync<FastFoodHandler>(h => h.SaveSettingsAsync(new SaveFastFoodCommand(new FastFoodSettings([new FastCategory(Guid.CreateVersion7(), "Drinks", [_coffee])], []))));
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _db.DisposeAsync();
        LocalDatabase.DeleteDirectory(_db.Directory);
        Directory.Delete(_photos, recursive: true);
    }

    private async Task DoAsync<T>(Func<T, Task> action) where T : notnull
    {
        await using var scope = _db.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<T>());
    }

    private async Task<string> CodeAsync()
    {
        PairingCode code = null!;
        await DoAsync<SelfOrderDesk>(async d => code = await d.NewPairingCodeAsync());
        return code.Code;
    }

    private async Task<PairKioskResult> StartAndPairAsync()
    {
        await DoAsync<SelfOrderDesk>(d => d.SetEnabledAsync(true));
        await Server.RefreshAsync();
        Server.IsRunning.ShouldBeTrue(Server.Problem);
        return await Client.PairAsync(Till, await CodeAsync(), "Door kiosk");
    }

    private object Order(decimal total, Guid? id = null) => new { requestId = id ?? Guid.CreateVersion7(), orderType = "TakeOut", name = "Ana", total,
        lines = new[] { new { itemId = _coffee, quantity = 2, picks = Array.Empty<object>() } } };

    /// <summary>With a Content-Length, the way a browser sends it.</summary>
    private Task<HttpResponseMessage> PostAsync(Uri address, object body) =>
        _http.PostAsync(address, new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    [Fact]
    public async Task A_customer_orders_on_the_page_and_the_cashier_takes_the_payment()
    {
        var paired = await StartAndPairAsync();
        paired.StoreName.ShouldNotBeNullOrWhiteSpace();
        var page = Gateway.Start(new KioskSetup(Till, paired.Key, "Door kiosk", paired.StoreName, "x"));

        var index = await _http.GetAsync(page);
        index.StatusCode.ShouldBe(HttpStatusCode.OK);
        index.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("default-src 'none'");
        foreach (var file in new[] { "order.js", "order.css", "inter-400.woff2", "inter-600.woff2", "inter-700.woff2" })
        {
            (await _http.GetAsync(new Uri(page, file))).StatusCode.ShouldBe(HttpStatusCode.OK, file);
        }

        var menu = await _http.GetAsync(new Uri(page, "menu"));
        (await menu.Content.ReadAsStringAsync()).ShouldContain("Iced coffee");
        using var again = new HttpRequestMessage(HttpMethod.Get, new Uri(page, "menu"));
        again.Headers.IfNoneMatch.Add(menu.Headers.ETag!);
        (await _http.SendAsync(again)).StatusCode.ShouldBe(HttpStatusCode.NotModified);

        (await (await PostAsync(new Uri(page, "price"), Order(0))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("total").GetDecimal().ShouldBe(160);
        var id = Guid.CreateVersion7();
        for (var i = 0; i < 2; i++) // sent twice after a lost answer: still one order
        {
            var sent = await PostAsync(new Uri(page, "orders"), Order(160, id));
            (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe("Q1");
        }

        var changed = await PostAsync(new Uri(page, "orders"), Order(150));
        (changed.StatusCode, await CodeOf(changed)).ShouldBe((HttpStatusCode.Conflict, "changed"));

        SelfOrderRow row = null!;
        CartInput cart = null!;
        await DoAsync<SelfOrderDesk>(async d => row = (await d.WaitingAsync()).ShouldHaveSingleItem());
        await DoAsync<SelfOrderDesk>(async d => cart = await d.OpenAsync(row.Id));
        await DoAsync<CheckoutHandler>(async h => (await h.CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 200)]))).Total.ShouldBe(160));
        await DoAsync<SelfOrderDesk>(async d => (await d.WaitingAsync()).ShouldBeEmpty());
        var kept = await _db.WithDbAsync(db => db.SelfOrders.AsNoTracking().SingleAsync());
        (kept.Status, kept.SaleId is null).ShouldBe((SelfOrderStatus.Paid, false));

        var asked = 0;
        Gateway.ExitAsked += (_, _) => asked++;
        (await _http.PostAsync(new Uri(page, "exit"), null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        asked.ShouldBe(1);
    }

    [Fact]
    public async Task Without_the_key_or_the_secret_path_nothing_is_given_out()
    {
        var paired = await StartAndPairAsync();
        var till = new Uri($"http://{Till}/");
        foreach (var path in new[] { "kiosk/menu", "kiosk/photo/a.jpg", "kiosk/anything" })
        {
            (await _http.GetAsync(new Uri(till, path))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized, path);
        }

        (await PostAsync(new Uri(till, "kiosk/orders"), Order(160))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await _http.GetAsync(till)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var page = Gateway.Start(new KioskSetup(Till, paired.Key, "Door kiosk", "S", "x"));
        (await _http.GetAsync(new Uri($"http://127.0.0.1:{page.Port}/index.html"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _http.GetAsync(new Uri($"http://127.0.0.1:{page.Port}/menu"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // A removed kiosk stops at once.
        Guid kiosk = default;
        await DoAsync<SelfOrderDesk>(async d => kiosk = (await d.GetSettingsAsync()).Kiosks.Single().Id);
        await DoAsync<SelfOrderDesk>(d => d.RemoveKioskAsync(kiosk));
        (await _http.GetAsync(new Uri(page, "menu"))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await DoAsync<SelfOrderDesk>(async d => (await d.WaitingAsync()).ShouldBeEmpty());
    }

    [Fact]
    public async Task Only_photos_of_the_menu_are_given_out()
    {
        await File.WriteAllBytesAsync(Path.Combine(_photos, "coffee.jpg"), [1, 2, 3]);
        await File.WriteAllBytesAsync(Path.Combine(_photos, "other.jpg"), [9]);
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE products SET image_file = 'coffee.jpg' WHERE sku = 'COFFEE'"));
        var paired = await StartAndPairAsync();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", paired.Key);
        var till = new Uri($"http://{Till}/kiosk/photo/");

        var photo = await _http.GetAsync(new Uri(till, "coffee.jpg"));
        (photo.StatusCode, photo.Content.Headers.ContentType!.MediaType, (await photo.Content.ReadAsByteArrayAsync()).Length).ShouldBe((HttpStatusCode.OK, "image/jpeg", 3));
        foreach (var name in new[] { "other.jpg", "..%2Funiversalpos.db", "%2Fetc%2Fpasswd" })
        {
            (await _http.GetAsync(new Uri(till, name))).StatusCode.ShouldBe(HttpStatusCode.NotFound, name);
        }
    }

    [Fact]
    public async Task Turned_off_the_till_stops_answering_and_the_page_says_so()
    {
        var paired = await StartAndPairAsync();
        var address = Till;
        var page = Gateway.Start(new KioskSetup(address, paired.Key, "Door kiosk", "S", "x"));
        await DoAsync<SelfOrderDesk>(d => d.SetEnabledAsync(false));
        await Server.RefreshAsync();
        Server.IsRunning.ShouldBeFalse();

        var menu = await _http.GetAsync(new Uri(page, "menu"));
        (menu.StatusCode, await CodeOf(menu)).ShouldBe((HttpStatusCode.ServiceUnavailable, "offline"));
        (await Should.ThrowAsync<ValidationException>(() => Client.PairAsync(address, "123456", null))).Message.ShouldContain("did not answer");
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("pos.example.com")]
    [InlineData("192.168.1")]
    [InlineData("192.168.1.20:99999")]
    [InlineData("192.168.1.20/path")]
    [InlineData("")]
    public void A_kiosk_only_accepts_an_address_in_the_stores_network(string typed) => Should.Throw<ValidationException>(() => Client.TillAddress(typed));

    [Fact]
    public async Task Broken_and_oversized_requests_are_refused_and_the_server_goes_on()
    {
        await StartAndPairAsync();
        (await RawAsync("hello\r\n\r\n")).ShouldStartWith("HTTP/1.1 400");
        (await RawAsync("DELETE / HTTP/1.1\r\n\r\n")).ShouldStartWith("HTTP/1.1 405");
        (await RawAsync("POST /kiosk/pair HTTP/1.1\r\nContent-Length: 999999\r\n\r\n")).ShouldStartWith("HTTP/1.1 413");
        (await RawAsync("POST /kiosk/pair HTTP/1.1\r\nContent-Length: -1\r\n\r\n")).ShouldStartWith("HTTP/1.1 400");
        (await RawAsync("POST /kiosk/pair HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n")).ShouldStartWith("HTTP/1.1 411");
        (await RawAsync("POST /kiosk/pair HTTP/1.1\r\nContent-Length: 3\r\n\r\n{x}")).ShouldStartWith("HTTP/1.1 400");
        (await RawAsync("GET / HTTP/1.1\r\nX: " + new string('a', 9000) + "\r\n\r\n")).ShouldStartWith("HTTP/1.1 431");
        (await _http.GetAsync(new Uri($"http://{Till}/kiosk/menu"))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private async Task<string> RawAsync(string text)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, Server.Port!.Value);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(text));
        using var reader = new StreamReader(client.GetStream());
        return await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(8));
    }

    [Fact]
    public void Only_private_addresses_count_as_the_stores_network()
    {
        foreach (var a in new[] { "127.0.0.1", "10.0.0.5", "172.16.0.1", "172.31.9.9", "192.168.1.2", "::ffff:192.168.1.2", "fe80::1", "fd00::1" })
        {
            SmallHttpServer.IsLocal(IPAddress.Parse(a)).ShouldBeTrue(a);
        }

        foreach (var a in new[] { "8.8.8.8", "172.32.0.1", "11.0.0.1", "192.169.0.1", "2001:4860:4860::8888" })
        {
            SmallHttpServer.IsLocal(IPAddress.Parse(a)).ShouldBeFalse(a);
        }
    }
}
