using System.Net;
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

    private KioskSetup Setup(PairKioskResult paired, string? address = null) => new(address ?? Till, paired.KioskId, paired.Key, "Door kiosk", paired.StoreName, "x");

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
        var page = Gateway.Start(Setup(paired));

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
        foreach (var path in new[] { "kiosk/menu", "kiosk/photo/a.jpg", $"kiosk/{paired.KioskId:N}" })
        {
            (await _http.GetAsync(new Uri(till, path))).StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }

        (await PostAsync(new Uri(till, "kiosk/orders"), Order(160))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostAsync(new Uri(till, $"kiosk/{Guid.NewGuid():N}"), Order(160))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await _http.GetAsync(till)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var page = Gateway.Start(Setup(paired));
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
        var till = new Uri(Gateway.Start(Setup(paired)), "photo/");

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
        var page = Gateway.Start(Setup(paired));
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
        (await _http.GetAsync(new Uri($"http://{Till}/kiosk/menu"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private Task<string> RawAsync(string text) => RawAsync(Encoding.ASCII.GetBytes(text));

    private async Task<string> RawAsync(byte[] message)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, Server.Port!.Value);
        await client.GetStream().WriteAsync(message);
        using var reader = new StreamReader(client.GetStream());
        return await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(8));
    }

    // ---- Attacks (docs/SPRINT-19.md §6) ----
    [Fact]
    public async Task Someone_listening_on_the_wifi_learns_nothing_and_cannot_send_it_again()
    {
        await DoAsync<SelfOrderDesk>(d => d.SetEnabledAsync(true));
        await Server.RefreshAsync();
        await using var wire = new Wire(Server.Port!.Value);
        var code = await CodeAsync();
        var paired = await Client.PairAsync(wire.Address, code, "Door kiosk");
        var page = Gateway.Start(Setup(paired, wire.Address));
        (await (await _http.GetAsync(new Uri(page, "menu"))).Content.ReadAsStringAsync()).ShouldContain("Iced coffee");
        (await PostAsync(new Uri(page, "orders"), Order(160))).StatusCode.ShouldBe(HttpStatusCode.OK);

        var heard = wire.Heard();
        foreach (var secret in new[] { code, code.Replace("-", "", StringComparison.Ordinal), paired.Key, "Iced coffee", "TakeOut", "requestId", "orders", paired.StoreName })
        {
            heard.ShouldNotContain(secret, Case.Insensitive);
        }

        // The recorded messages, sent once more: refused, and no second order.
        foreach (var message in wire.Requests())
        {
            (await RawAsync(message)).ShouldNotStartWith("HTTP/1.1 200");
        }

        await DoAsync<SelfOrderDesk>(async d => (await d.WaitingAsync()).Count.ShouldBe(1));

        // The till started again: old recordings are worth nothing, and the kiosk goes on by itself.
        var port = Server.Port!.Value;
        await Server.DisposeAsync();
        await using var again = ActivatorUtilities.CreateInstance<SelfOrderServer>(_db.Services, new SelfOrderServerOptions(port, _photos));
        await again.RefreshAsync();
        again.IsRunning.ShouldBeTrue(again.Problem);
        using (var old = new TcpClient())
        {
            await old.ConnectAsync(IPAddress.Loopback, port);
            await old.GetStream().WriteAsync(wire.Requests()[^1]);
            using var reader = new StreamReader(old.GetStream());
            (await reader.ReadToEndAsync()).ShouldStartWith("HTTP/1.1 412");
        }

        (await PostAsync(new Uri(page, "orders"), Order(160))).StatusCode.ShouldBe(HttpStatusCode.OK);
        await DoAsync<SelfOrderDesk>(async d => (await d.WaitingAsync()).Count.ShouldBe(2));
    }

    [Fact]
    public async Task A_message_changed_on_the_way_is_not_believed()
    {
        var paired = await StartAndPairAsync();
        await using var wire = new Wire(Server.Port!.Value);
        var page = Gateway.Start(Setup(paired, wire.Address));
        (await _http.GetAsync(new Uri(page, "menu"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        var id = Guid.CreateVersion7();

        wire.ChangeRequests = true;
        (await PostAsync(new Uri(page, "orders"), Order(160, id))).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        await DoAsync<SelfOrderDesk>(async d => (await d.WaitingAsync()).ShouldBeEmpty());

        // The till took this one but the kiosk can't believe the answer: sending it again gives the same number.
        (wire.ChangeRequests, wire.ChangeReplies) = (false, true);
        (await PostAsync(new Uri(page, "orders"), Order(160, id))).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        wire.ChangeReplies = false;
        (await (await PostAsync(new Uri(page, "orders"), Order(160, id))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe("Q1");
        await DoAsync<SelfOrderDesk>(async d => (await d.WaitingAsync()).Count.ShouldBe(1));
    }

    [Fact]
    public async Task A_device_that_keeps_trying_is_blocked_and_reported_until_a_new_code_is_made()
    {
        var paired = await StartAndPairAsync();
        var fake = Gateway.Start(Setup(paired with { Key = new string('A', 64) })); // knows the kiosk's id but not its key
        for (var i = 0; i < IntruderMaxStrikes; i++)
        {
            (await PostAsync(new Uri(fake, "orders"), Order(160))).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        }

        var signal = _db.Services.GetRequiredService<SelfOrderSignal>();
        signal.LastAttack!.Address.ShouldBe("127.0.0.1");
        (await _db.WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "selforder.blocked"))).ShouldBe(1);
        var page = Gateway.Start(Setup(paired));
        (await _http.GetAsync(new Uri(page, "menu"))).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable); // here it is the same address

        await CodeAsync();
        (await _http.GetAsync(new Uri(page, "menu"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        await DoAsync<SelfOrderDesk>(async d => (await d.WaitingAsync()).ShouldBeEmpty());
    }

    private const int IntruderMaxStrikes = 10;

    [Fact]
    public async Task One_device_cannot_take_all_connections()
    {
        await StartAndPairAsync();
        var open = new List<TcpClient>();
        try
        {
            for (var i = 0; i < SmallHttpServer.MaxConnectionsPerAddress; i++)
            {
                var client = new TcpClient();
                open.Add(client);
                await client.ConnectAsync(IPAddress.Loopback, Server.Port!.Value);
            }

            using var more = new TcpClient();
            await more.ConnectAsync(IPAddress.Loopback, Server.Port!.Value);
            var closed = false;
            try
            {
                closed = await more.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(5)) == 0;
            }
            catch (IOException)
            {
                closed = true;
            }

            closed.ShouldBeTrue();
        }
        finally
        {
            open.ForEach(c => c.Dispose());
        }
    }

    [Fact]
    public async Task A_wrong_code_and_a_pause_are_told_in_plain_words()
    {
        var paired = await StartAndPairAsync();
        await CodeAsync();
        (await Should.ThrowAsync<ValidationException>(() => Client.PairAsync(Till, "2345-6789-ABCD", "X"))).Message.ShouldContain("code is not right");

        var page = Gateway.Start(Setup(paired));
        (await _http.GetAsync(new Uri(page, "menu"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        await DoAsync<SelfOrderDesk>(d => d.SetPausedAsync(true));
        var menu = await _http.GetAsync(new Uri(page, "menu"));
        (menu.StatusCode, await CodeOf(menu)).ShouldBe((HttpStatusCode.Conflict, "closed")); // also the copy of the menu is not given out
        (await Should.ThrowAsync<ValidationException>(() => PairPausedAsync())).Message.ShouldContain("paused");
        await DoAsync<SelfOrderDesk>(d => d.SetPausedAsync(false));
        (await _http.GetAsync(new Uri(page, "menu"))).StatusCode.ShouldBe(HttpStatusCode.OK);

        async Task PairPausedAsync() => await Client.PairAsync(Till, await CodeAsync(), "X");
    }

    [Fact]
    public async Task A_customers_phone_gets_the_menu_with_the_qr_code_and_nothing_else()
    {
        await File.WriteAllBytesAsync(Path.Combine(_photos, "coffee.jpg"), [1, 2, 3]);
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE products SET image_file = 'coffee.jpg' WHERE sku = 'COFFEE'"));
        await DoAsync<SelfOrderDesk>(d => d.SetPhonesEnabledAsync(true));
        await Server.RefreshAsync();
        var token = string.Empty;
        await DoAsync<SelfOrderDesk>(async d => token = (await d.GetSettingsAsync()).Phones!.Token);
        var page = new Uri($"http://{Till}/m/{token}/");
        using var phone = new HttpClient(new SocketsHttpHandler { UseProxy = false, CookieContainer = new CookieContainer() });

        var index = await phone.GetAsync(page);
        (await index.Content.ReadAsStringAsync()).ShouldContain("order.js");
        index.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("frame-ancestors 'none'");
        index.Headers.GetValues("Set-Cookie").Single().ShouldContain("HttpOnly");
        (await phone.GetAsync(page)).Headers.Contains("Set-Cookie").ShouldBeFalse(); // it keeps the name it has
        (await phone.GetAsync(new Uri(page, "order.js"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await (await phone.GetAsync(new Uri(page, "menu"))).Content.ReadAsStringAsync()).ShouldContain("Iced coffee");
        (await phone.GetAsync(new Uri(page, "photo/coffee.jpg"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        foreach (var path in new[] { "photo/..%2Funiversalpos.db", "photo/other.jpg", "exit", "anything" })
        {
            (await phone.GetAsync(new Uri(page, path))).StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }

        async Task<HttpResponseMessage> SendAsync(HttpClient from) =>
            await from.PostAsync(new Uri(page, "orders"), new StringContent(JsonSerializer.Serialize(Order(160)), Encoding.UTF8, "application/json"));
        (await (await SendAsync(phone)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe("Q1");
        var second = await SendAsync(phone);
        (second.StatusCode, await CodeOf(second)).ShouldBe((HttpStatusCode.Conflict, "busy"));
        (await SendAsync(_http)).StatusCode.ShouldBe(HttpStatusCode.OK); // another phone

        // The kiosk's door is closed while only phones are on, an old code shows a plain page, and what browsers ask for by themselves is no attack.
        await Should.ThrowAsync<ValidationException>(() => Client.PairAsync(Till, "2345-6789-ABCD", "X"));
        for (var i = 0; i < 12; i++)
        {
            (await phone.GetAsync(new Uri($"http://{Till}/favicon.ico"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        await DoAsync<SelfOrderDesk>(d => d.NewPhoneCodeAsync());
        var old = await phone.GetAsync(page);
        old.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await old.Content.ReadAsStringAsync()).ShouldContain("order at the counter");
        (await SendAsync(phone)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        _db.Services.GetRequiredService<SelfOrderSignal>().LastAttack.ShouldBeNull();
    }

    /// <summary>Someone between the kiosk and the till: hears everything and can change it.</summary>
    private sealed class Wire : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<byte[]> _requests = [];
        private readonly List<byte[]> _replies = [];
        private readonly Task _loop;

        public Wire(int till)
        {
            _listener.Start();
            _loop = Task.Run(() => LoopAsync(till));
        }

        public string Address => $"127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

        public bool ChangeRequests { get; set; }

        public bool ChangeReplies { get; set; }

        public IReadOnlyList<byte[]> Requests() => [.. _requests];

        public string Heard() => string.Concat(_requests.Concat(_replies).Select(Encoding.Latin1.GetString));

        private async Task LoopAsync(int till)
        {
            try
            {
                while (true)
                {
                    using var kiosk = await _listener.AcceptTcpClientAsync();
                    using var server = new TcpClient();
                    await server.ConnectAsync(IPAddress.Loopback, till);
                    var request = await ReadRequestAsync(kiosk.GetStream());
                    _requests.Add(request);
                    await server.GetStream().WriteAsync(ChangeRequests ? Changed(request) : request);
                    using var reply = new MemoryStream();
                    await server.GetStream().CopyToAsync(reply);
                    _replies.Add(reply.ToArray());
                    await kiosk.GetStream().WriteAsync(ChangeReplies ? Changed(reply.ToArray()) : reply.ToArray());
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException)
            {
            }
        }

        private static byte[] Changed(byte[] message) => [.. message[..^1], (byte)(message[^1] ^ 1)];

        private static async Task<byte[]> ReadRequestAsync(NetworkStream stream)
        {
            var all = new List<byte>();
            var buffer = new byte[8192];
            while (true)
            {
                all.AddRange(buffer.AsSpan(0, await stream.ReadAsync(buffer)));
                var text = Encoding.Latin1.GetString([.. all]);
                var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end > 0 && all.Count >= end + 4 + int.Parse(text[..end].Split("Content-Length: ")[1].Split("\r\n")[0], System.Globalization.CultureInfo.InvariantCulture))
                {
                    return [.. all];
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Dispose();
            await _loop;
        }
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
