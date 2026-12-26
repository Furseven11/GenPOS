using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Food.SelfOrdering;

namespace UniversalPOS.Infrastructure.SelfOrdering;

/// <param name="Port">The port kiosks connect to. The Beta app uses another one, so both can run on one PC.</param>
/// <param name="PhotosDirectory">Where the product photos are.</param>
public sealed record SelfOrderServerOptions(int Port, string PhotosDirectory);

internal sealed record RefusalBody(string Code, string Message);

internal sealed record PairBody(string? Code, string? Name);

internal sealed record PriceBody(decimal Total);

/// <summary>
/// The till's side of self-ordering (docs/SPRINT-19.md §2): answers paired kiosks in the store's network with the menu, photos, a price
/// and a place on the "Waiting to pay" list. It runs only while self-ordering is on, and can do nothing else.
/// </summary>
public sealed class SelfOrderServer : IAsyncDisposable
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The menu is worked out at most this often, however many kiosks ask.</summary>
    private static readonly TimeSpan MenuAge = TimeSpan.FromSeconds(15);

    private readonly SelfOrderServerOptions _options;
    private readonly IServiceScopeFactory _scopes;
    private readonly SelfOrderSignal _signal;
    private readonly ILogger<SelfOrderServer> _logger;
    private readonly SemaphoreSlim _starting = new(1, 1);
    private readonly SemaphoreSlim _menuGate = new(1, 1);
    private SmallHttpServer? _server;
    private MenuCopy? _menu;

    public SelfOrderServer(SelfOrderServerOptions options, IServiceScopeFactory scopes, SelfOrderSignal signal, ILogger<SelfOrderServer> logger)
    {
        ArgumentNullException.ThrowIfNull(signal);
        (_options, _scopes, _signal, _logger) = (options, scopes, signal, logger);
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
                var server = new SmallHttpServer(AnswerAsync, _logger);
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

    private async Task<SmallHttpReply> AnswerAsync(SmallHttpRequest request, CancellationToken ct)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<SelfOrderHandler>();
            if (request is { Method: "POST", Path: "/kiosk/pair" })
            {
                var pair = Read<PairBody>(request);
                return Reply(200, await handler.PairAsync(pair.Code, pair.Name, ct));
            }

            if (!request.Path.StartsWith("/kiosk/", StringComparison.Ordinal))
            {
                return SmallHttpReply.Text(404, "Please order at the counter.");
            }

            var auth = request.Header("Authorization");
            if (await handler.FindKioskAsync(auth?.StartsWith("Bearer ", StringComparison.Ordinal) == true ? auth[7..] : null, ct) is not { } kiosk)
            {
                return Refuse(401, "unpaired", "Please order at the counter.");
            }

            switch (request.Method, request.Path)
            {
                case ("GET", "/kiosk/menu"):
                    var menu = await MenuAsync(ct);
                    return request.Header("If-None-Match") == menu.Tag ? new SmallHttpReply(304, "application/json", [], [("ETag", menu.Tag)])
                        : new SmallHttpReply(200, "application/json", menu.Body, [("ETag", menu.Tag), ("Cache-Control", "no-cache")]);
                case ("GET", _) when request.Path.StartsWith("/kiosk/photo/", StringComparison.Ordinal):
                    return await PhotoAsync(request.Path["/kiosk/photo/".Length..], ct);
                case ("POST", "/kiosk/price"):
                    return Reply(200, new PriceBody(await handler.PriceAsync(Read<SelfOrderRequest>(request), ct)));
                case ("POST", "/kiosk/orders"):
                    return Reply(200, await handler.SubmitAsync(kiosk, Read<SelfOrderRequest>(request), ct));
                default:
                    return SmallHttpReply.Text(404, "Not found");
            }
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

    private async Task<MenuCopy> MenuAsync(CancellationToken ct)
    {
        await _menuGate.WaitAsync(ct);
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<SelfOrderHandler>();
            if (_menu is { } copy && Environment.TickCount64 - copy.MadeAt < MenuAge.TotalMilliseconds && await handler.IsOnAsync(ct))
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

    private static T Read<T>(SmallHttpRequest request) => JsonSerializer.Deserialize<T>(request.Body, Json) ?? throw new JsonException();

    private static SmallHttpReply Reply<T>(int status, T body) => new(status, "application/json", JsonSerializer.SerializeToUtf8Bytes(body, Json));

    internal static SmallHttpReply Refuse(int status, string code, string message) => Reply(status, new RefusalBody(code, message));

    public async ValueTask DisposeAsync()
    {
        _signal.SettingsChanged -= OnSettingsChanged;
        if (_server is { } server)
        {
            _server = null;
            await server.DisposeAsync();
        }
    }
}
