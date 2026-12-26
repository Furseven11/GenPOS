using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Food.SelfOrdering;
using UniversalPOS.Contracts.SelfOrdering;
using UniversalPOS.Domain.Food;

namespace UniversalPOS.Infrastructure.SelfOrdering;

/// <param name="Port">The port kiosks connect to. The Beta app uses another one, so both can run on one PC.</param>
/// <param name="PhotosDirectory">Where the product photos are.</param>
public sealed record SelfOrderServerOptions(int Port, string PhotosDirectory);

internal sealed record RefusalBody(string Code, string Message);

internal sealed record PairBody(string? Code, string? Name);

internal sealed record PriceBody(decimal Total);

/// <summary>
/// The till's side of self-ordering (docs/SPRINT-19.md §2): answers paired kiosks in the store's network with the menu, photos, a price
/// and a place on the "Waiting to pay" list. It runs only while self-ordering is on, and can do nothing else. All messages are sealed
/// (<see cref="KioskSeal"/>).
/// </summary>
public sealed class SelfOrderServer : IAsyncDisposable
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal const string Route = "/kiosk/";
    private const string PhoneRoute = "/m/";
    private const string PhoneCookie = "phone";
    internal const string Sealed = "application/octet-stream";

    internal static readonly byte[] PairRequest = "pair request v1"u8.ToArray();
    internal static readonly byte[] PairReply = "pair reply v1"u8.ToArray();

    /// <summary>The menu is worked out at most this often, however many kiosks ask.</summary>
    private static readonly TimeSpan MenuAge = TimeSpan.FromSeconds(15);

    private readonly SelfOrderServerOptions _options;
    private readonly IServiceScopeFactory _scopes;
    private readonly SelfOrderSignal _signal;
    private readonly ILogger<SelfOrderServer> _logger;
    private readonly SemaphoreSlim _starting = new(1, 1);
    private readonly SemaphoreSlim _menuGate = new(1, 1);
    private readonly SemaphoreSlim _phoneWork = new(4, 4);
    private readonly KioskPairing _pairing;
    private readonly IntruderGuard _guard;
    private DateTimeOffset _forgivenAt = DateTimeOffset.MinValue;
    private volatile TillRound _round = new();
    private SmallHttpServer? _server;
    private OnlinePhones? _online;
    private MenuCopy? _menu;

    public SelfOrderServer(SelfOrderServerOptions options, IServiceScopeFactory scopes, SelfOrderSignal signal, KioskPairing pairing, IClock clock,
        ILogger<SelfOrderServer> logger)
    {
        ArgumentNullException.ThrowIfNull(signal);
        (_options, _scopes, _signal, _pairing, _logger) = (options, scopes, signal, pairing, logger);
        _guard = new IntruderGuard(() => clock.UtcNow);
        signal.SettingsChanged += OnSettingsChanged;
    }

    private sealed record MenuCopy(byte[] Body, string Tag, IReadOnlySet<string> Photos, long MadeAt);

    public bool IsRunning => _server is not null;

    /// <summary>The port in use while it runs.</summary>
    public int? Port => _server?.Port;

    /// <summary>Why it is on but not running, in words for the set-up screen.</summary>
    public string? Problem { get; private set; }

    /// <summary>Raised after it started, stopped or failed to start.</summary>
    public event EventHandler? StateChanged;

    private async void OnSettingsChanged(object? sender, EventArgs e) => await RefreshAsync();

    /// <summary>Starts or stops to match the settings. Safe to call at any time; it never throws.</summary>
    public async Task RefreshAsync()
    {
        await _starting.WaitAsync();
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var on = await scope.ServiceProvider.GetRequiredService<SelfOrderHandler>().IsOnAsync();
            await RefreshOnlineAsync(on && (await scope.ServiceProvider.GetRequiredService<SelfOrderHandler>().PhoneSettingsAsync()) is { Enabled: true, Online: true });
            if (on == IsRunning)
            {
                return;
            }

            if (_server is { } old)
            {
                _server = null;
                await old.DisposeAsync();
            }

            Problem = null;
            if (on)
            {
                var server = new SmallHttpServer(AnswerAsync, _logger, IsBlocked);
                server.Start(IPAddress.Any, _options.Port);
                _server = server;
            }
        }
        catch (SocketException ex)
        {
            _logger.LogWarning(ex, "Self-ordering could not start on port {Port}", _options.Port);
            Problem = $"Another program on this device uses port {_options.Port}. Restart the device, then open the app again.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Self-ordering could not be started or stopped");
            Problem = "Self-ordering could not start. Restart the app.";
        }
        finally
        {
            _starting.Release();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task RefreshOnlineAsync(bool on)
    {
        if (on == _online is not null)
        {
            return;
        }

        if (_online is { } old)
        {
            _online = null;
            await old.DisposeAsync();
            return;
        }

        _online = new OnlinePhones(_scopes, (call, ct) => PhoneWorkAsync(handler => PhoneRequestAsync(handler, call, null, true, ct), ct), _logger,
            () => StateChanged?.Invoke(this, EventArgs.Empty));
        _online.Start();
    }

    /// <summary>Why the menu can't be opened over the internet now; null while it works or is off.</summary>
    public string? OnlineProblem => _online?.Problem;

    /// <summary>This device's addresses in the store's network, with the port only when it is not the one kiosks try by themselves.</summary>
    public static IReadOnlyList<string> Addresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetIPProperties())
                .OrderByDescending(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) // the real network first, virtual ones after
                .SelectMany(p => p.UnicastAddresses).Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && SmallHttpServer.IsLocal(a) && a.GetAddressBytes()[0] != 169)
                .Select(a => a.ToString()).Distinct().ToList();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return [];
        }
    }

    /// <summary>
    /// What this till listens to: a sealed request of a paired kiosk, a sealed request to become one, and phones with the secret of the
    /// store's QR code. Anything else for the kiosks is a strike for the address it came from.
    /// </summary>
    private async Task<SmallHttpReply> AnswerAsync(SmallHttpRequest request, CancellationToken ct)
    {
        if (request.Path.StartsWith(PhoneRoute, StringComparison.Ordinal))
        {
            return await PhoneAsync(request, ct);
        }

        if (request is { Method: "GET" } && !request.Path.StartsWith(Route, StringComparison.Ordinal))
        {
            return OrderPage.Gone; // what a browser asks for by itself, such as an icon, or half an address: no attack
        }

        if (request.Method != "POST" || !request.Path.StartsWith(Route, StringComparison.Ordinal))
        {
            return await StrikeAsync(request, SmallHttpReply.Text(404, "Please order at the counter."), ct);
        }

        var target = request.Path[Route.Length..];
        return target == "pair" ? await PairAsync(request, ct)
            : Guid.TryParseExact(target, "N", out var id) ? await KioskAsync(id, request, ct)
            : await StrikeAsync(request, SmallHttpReply.Text(404, "Not found"), ct);
    }

    /// <summary>
    /// A customer's phone: the page and the same few requests a kiosk has. The secret in the address comes from the QR code. This is plain
    /// HTTP, because a phone trusts no certificate a till could have, so a phone gets nothing that is not on the menu board.
    /// </summary>
    private async Task<SmallHttpReply> PhoneAsync(SmallHttpRequest request, CancellationToken ct)
    {
        var parts = request.Path[PhoneRoute.Length..].Split('/', 2);
        bool known;
        await using (var scope = _scopes.CreateAsyncScope())
        {
            known = parts.Length == 2 && await scope.ServiceProvider.GetRequiredService<SelfOrderHandler>().IsPhoneTokenAsync(parts[0], ct);
        }

        if (!known)
        {
            return OrderPage.Gone;
        }

        var phone = PhoneOf(request);
        if (request.Method == "GET" && OrderPage.Find(parts[1].Length == 0 ? "index.html" : parts[1]) is { } file)
        {
            return phone is not null || parts[1].Length > 0 ? file
                : file with { Headers = [.. file.Headers!, ("Set-Cookie", $"{PhoneCookie}={Convert.ToHexString(RandomNumberGenerator.GetBytes(16))}; Path={PhoneRoute}; Max-Age=86400; HttpOnly; SameSite=Lax")] };
        }

        return await PhoneWorkAsync(handler => PhoneRequestAsync(handler, new PhoneCallDto(Guid.Empty, request.Method, parts[1],
                phone ?? request.From.ToString(), request.From.ToString(), request.Body), request.Header("If-None-Match"), false, ct), ct);
    }

    /// <summary>Many phones, or one that asks without end, must not slow down the cashier's own work.</summary>
    private async Task<SmallHttpReply> PhoneWorkAsync(Func<SelfOrderHandler, Task<SmallHttpReply>> work, CancellationToken ct)
    {
        await _phoneWork.WaitAsync(ct);
        try
        {
            return await SafelyAsync(work);
        }
        finally
        {
            _phoneWork.Release();
        }
    }

    private async Task<SmallHttpReply> PhoneRequestAsync(SelfOrderHandler handler, PhoneCallDto call, string? known, bool online, CancellationToken ct)
    {
        switch (call.Method, call.Path)
        {
            case ("GET", "menu"):
                return await handler.IsOpenAsync(SelfOrderSource.Phone, ct) ? MenuReply(await MenuAsync(ct), known)
                    : Refuse(409, "closed", "Please order at the counter.");
            case ("GET", { } path) when path.StartsWith("photo/", StringComparison.Ordinal):
                return await PhotoAsync(path["photo/".Length..], ct);
            case ("POST", "price"):
                return Reply(200, new PriceBody(await handler.PriceAsync(Read<SelfOrderRequest>(call.Body ?? []), SelfOrderSource.Phone, ct)));
            case ("POST", "orders"):
                return Reply(200, await handler.SubmitFromPhoneAsync(call.Phone, call.Address, Read<SelfOrderRequest>(call.Body ?? []), online, ct));
            default:
                return SmallHttpReply.Text(404, "Not found");
        }
    }

    /// <summary>The random name this till gave the phone, or null.</summary>
    private static string? PhoneOf(SmallHttpRequest request) =>
        request.Header("Cookie")?.Split(';').Select(c => c.Trim().Split('=', 2)).FirstOrDefault(c => c.Length == 2 && c[0] == PhoneCookie)?[1] is { Length: 32 } id
        && id.All(char.IsAsciiHexDigit) ? id : null;

    private static SmallHttpReply MenuReply(MenuCopy menu, string? known) => known == menu.Tag
        ? new SmallHttpReply(304, "application/json", [], [("ETag", menu.Tag)])
        : new SmallHttpReply(200, "application/json", menu.Body, [("ETag", menu.Tag), ("Cache-Control", "no-cache")]);

    private async Task<SmallHttpReply> PairAsync(SmallHttpRequest request, CancellationToken ct)
    {
        if (_pairing.CurrentKey() is not { } key || KioskSeal.Open(key, PairRequest, request.Body) is not { } opened)
        {
            return await StrikeAsync(request, SmallHttpReply.Text(400, "Wrong code"), ct);
        }

        var reply = await SafelyAsync(async handler =>
        {
            var pair = Read<PairBody>(opened.Body);
            return Reply(200, await handler.PairAsync(pair.Code, pair.Name, ct));
        });
        return new SmallHttpReply(200, Sealed, KioskSeal.Seal(key, [.. PairReply, .. request.Body.AsSpan(0, KioskSeal.NonceLength)],
            new SealedHead(Status: reply.Status, Type: reply.ContentType), reply.Body));
    }

    private async Task<SmallHttpReply> KioskAsync(Guid id, SmallHttpRequest request, CancellationToken ct)
    {
        PairedKiosk? kiosk;
        await using (var scope = _scopes.CreateAsyncScope())
        {
            kiosk = await scope.ServiceProvider.GetRequiredService<SelfOrderHandler>().FindKioskAsync(id, ct);
        }

        if (kiosk is null)
        {
            return await StrikeAsync(request, SmallHttpReply.Text(401, "Please order at the counter."), ct);
        }

        var round = _round;
        if (round.IsOver)
        {
            _round = round = new TillRound();
        }

        // A kiosk that does not know this round yet learns it here and asks again. The id is no secret.
        if (request.Body.Length < TillRound.Length || !request.Body.AsSpan(0, TillRound.Length).SequenceEqual(round.Id))
        {
            return new SmallHttpReply(412, Sealed, round.Id);
        }

        var message = request.Body.AsMemory(TillRound.Length);
        var keys = new KioskKeys(kiosk.Id, kiosk.Key, round.Id);
        if (keys.OpenRequest(message.Span) is not { } opened || !round.Take(message.Span[..KioskSeal.NonceLength]))
        {
            return await StrikeAsync(request, SmallHttpReply.Text(400, "Refused"), ct); // forged, changed on the way, or sent before
        }

        var reply = await SafelyAsync(handler => DoAsync(handler, kiosk, opened.Head, opened.Body, ct));
        string? Header(string name) => reply.Headers?.FirstOrDefault(h => h.Name == name).Value;
        return new SmallHttpReply(200, Sealed, keys.SealReply(message.Span[..KioskSeal.NonceLength],
            new SealedHead(Status: reply.Status, Type: reply.ContentType, ETag: Header("ETag"), Cache: Header("Cache-Control")), reply.Body));
    }

    private async Task<SmallHttpReply> DoAsync(SelfOrderHandler handler, PairedKiosk kiosk, SealedHead head, byte[] body, CancellationToken ct)
    {
        switch (head.Method, head.Path)
        {
            case ("GET", "menu"):
                return await handler.IsOpenAsync(SelfOrderSource.Kiosk, ct) ? MenuReply(await MenuAsync(ct), head.IfNoneMatch)
                    : Refuse(409, "closed", "Please order at the counter.");
            case ("GET", { } path) when path.StartsWith("photo/", StringComparison.Ordinal):
                return await PhotoAsync(path["photo/".Length..], ct);
            case ("POST", "price"):
                return Reply(200, new PriceBody(await handler.PriceAsync(Read<SelfOrderRequest>(body), SelfOrderSource.Kiosk, ct)));
            case ("POST", "orders"):
                return Reply(200, await handler.SubmitAsync(kiosk, Read<SelfOrderRequest>(body), ct));
            default:
                return SmallHttpReply.Text(404, "Not found");
        }
    }

    /// <summary>Does the work and puts every refusal in words the kiosk understands, so that it can be sealed as well.</summary>
    private async Task<SmallHttpReply> SafelyAsync(Func<SelfOrderHandler, Task<SmallHttpReply>> work)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            return await work(scope.ServiceProvider.GetRequiredService<SelfOrderHandler>());
        }
        catch (SelfOrderRefusedException ex)
        {
            if (ex.Reason == SelfOrderRefusal.Changed)
            {
                _menu = null; // the kiosk asks for the new menu next
            }

            return Refuse(409, ex.Reason switch { SelfOrderRefusal.Changed => "changed", SelfOrderRefusal.Busy => "busy", _ => "closed" }, ex.Message);
        }
        catch (ValidationException ex)
        {
            return Refuse(400, "invalid", ex.Message);
        }
        catch (JsonException)
        {
            return Refuse(400, "invalid", "The request could not be read.");
        }
    }

    private bool IsBlocked(IPAddress address)
    {
        if (_pairing.MadeAt > _forgivenAt)
        {
            _forgivenAt = _pairing.MadeAt; // a kiosk is being added: a mistyped code before must not keep it out
            _guard.Forgive();
        }

        return _guard.IsBlocked(address);
    }

    private async Task<SmallHttpReply> StrikeAsync(SmallHttpRequest request, SmallHttpReply reply, CancellationToken ct)
    {
        if (_guard.Strike(request.From))
        {
            _logger.LogWarning("Self-ordering blocked a device in the store's network for {Minutes} minutes", IntruderGuard.BlockTime.TotalMinutes);
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<SelfOrderHandler>().ReportAttackAsync(request.From.ToString(), ct);
        }

        return reply;
    }

    private async Task<MenuCopy> MenuAsync(CancellationToken ct)
    {
        await _menuGate.WaitAsync(ct);
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<SelfOrderHandler>();
            if (_menu is { } copy && Environment.TickCount64 - copy.MadeAt < MenuAge.TotalMilliseconds && await handler.IsOpenAsync(null, ct))
            {
                return copy;
            }

            var menu = await handler.MenuAsync(ct);
            var body = JsonSerializer.SerializeToUtf8Bytes(menu, Json);
            var photos = menu.Categories.SelectMany(c => c.Items).Where(i => i.Photo is not null).Select(i => i.Photo!).ToHashSet(StringComparer.Ordinal);
            return _menu = new MenuCopy(body, $"\"{Convert.ToHexString(SHA256.HashData(body))[..24]}\"", photos, Environment.TickCount64);
        }
        finally
        {
            _menuGate.Release();
        }
    }

    /// <summary>Only photos of the menu are given out: the name must be one the menu itself holds, so it can't point anywhere else.</summary>
    private async Task<SmallHttpReply> PhotoAsync(string name, CancellationToken ct)
    {
        if (!(await MenuAsync(ct)).Photos.Contains(name) || Path.GetFileName(name) != name)
        {
            return SmallHttpReply.Text(404, "Not found");
        }

        var path = Path.Combine(_options.PhotosDirectory, name);
        return File.Exists(path)
            ? new SmallHttpReply(200, name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg", await File.ReadAllBytesAsync(path, ct),
                [("Cache-Control", "private, max-age=86400")]) // a changed photo gets a new name
            : SmallHttpReply.Text(404, "Not found");
    }

    private static T Read<T>(byte[] body) => JsonSerializer.Deserialize<T>(body, Json) ?? throw new JsonException();

    private static SmallHttpReply Reply<T>(int status, T body) => new(status, "application/json", JsonSerializer.SerializeToUtf8Bytes(body, Json));

    internal static SmallHttpReply Refuse(int status, string code, string message) => Reply(status, new RefusalBody(code, message));

    public async ValueTask DisposeAsync()
    {
        _signal.SettingsChanged -= OnSettingsChanged;
        if (_online is { } online)
        {
            _online = null;
            await online.DisposeAsync();
        }

        if (_server is { } server)
        {
            _server = null;
            await server.DisposeAsync();
        }
    }
}
