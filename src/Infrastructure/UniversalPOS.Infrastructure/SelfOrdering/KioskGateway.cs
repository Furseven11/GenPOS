using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Food.SelfOrdering;

namespace UniversalPOS.Infrastructure.SelfOrdering;

/// <summary>
/// On the kiosk (docs/SPRINT-19.md §2): serves the ordering page to the kiosk's own web view and passes its requests to the till with
/// the kiosk's key, which the page never sees. It listens on 127.0.0.1 only, under a secret path made new at every start, so other
/// apps on the device can't use it.
/// </summary>
public sealed class KioskGateway(KioskTillClient till, ILogger<KioskGateway> logger) : IAsyncDisposable
{
    /// <summary>The page is ours alone: nothing from elsewhere is loaded, run or sent.</summary>
    private const string PagePolicy = "default-src 'none'; script-src 'self'; style-src 'self'; font-src 'self'; img-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'";

    private static readonly Dictionary<string, string> Files = new(StringComparer.Ordinal)
    {
        ["index.html"] = "text/html; charset=utf-8",
        ["order.css"] = "text/css; charset=utf-8",
        ["order.js"] = "text/javascript; charset=utf-8",
        ["inter-400.woff2"] = "font/woff2",
        ["inter-600.woff2"] = "font/woff2",
        ["inter-700.woff2"] = "font/woff2",
    };

    private readonly string _secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    private SmallHttpServer? _server;
    private KioskSetup? _setup;

    /// <summary>The store name was held for three seconds. Raised from any thread.</summary>
    public event EventHandler? ExitAsked;

    /// <summary>Starts for this set-up (again after an address change) and returns the page's address.</summary>
    public Uri Start(KioskSetup setup)
    {
        _setup = setup;
        if (_server is null)
        {
            var server = new SmallHttpServer(AnswerAsync, logger);
            server.Start(IPAddress.Loopback, 0);
            _server = server;
        }

        return new Uri($"http://127.0.0.1:{_server.Port}/{_secret}/index.html");
    }

    private async Task<SmallHttpReply> AnswerAsync(SmallHttpRequest request, CancellationToken ct)
    {
        if (_setup is not { } setup || !request.Path.StartsWith($"/{_secret}/", StringComparison.Ordinal))
        {
            return SmallHttpReply.Text(404, "Not found");
        }

        var path = request.Path[(_secret.Length + 2)..];
        if (request.Method == "GET" && Files.TryGetValue(path, out var type))
        {
            return new SmallHttpReply(200, type, File(path), [("Content-Security-Policy", PagePolicy), ("Cache-Control", "no-cache")]);
        }

        switch (request.Method, path)
        {
            case ("GET", "menu"):
            case ("POST", "price" or "orders"):
            case ("GET", _) when path.StartsWith("photo/", StringComparison.Ordinal) && path.IndexOfAny(['\\', '%', '?', '#']) < 0 && !path.Contains("..", StringComparison.Ordinal):
                return await till.ForwardAsync(setup, request.Method, $"kiosk/{path}", request.Body, request.Header("If-None-Match"), ct)
                       ?? SelfOrderServer.Refuse(503, "offline", "Please order at the counter.");
            case ("POST", "exit"):
                ExitAsked?.Invoke(this, EventArgs.Empty);
                return new SmallHttpReply(204, "text/plain", []);
            default:
                return SmallHttpReply.Text(404, "Not found");
        }
    }

    private static byte[] File(string name)
    {
        using var stream = typeof(KioskGateway).Assembly.GetManifestResourceStream($"selforder/{name}")
                           ?? throw new InvalidOperationException($"The ordering page's file {name} is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is { } server)
        {
            _server = null;
            await server.DisposeAsync();
        }
    }
}
