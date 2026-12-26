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
        if (request.Method == "GET" && OrderPage.Find(path) is { } file)
        {
            return file;
        }

        switch (request.Method, path)
        {
            case ("GET", "menu"):
            case ("POST", "price" or "orders"):
            case ("GET", _) when path.StartsWith("photo/", StringComparison.Ordinal) && path.IndexOfAny(['\\', '%', '?', '#']) < 0 && !path.Contains("..", StringComparison.Ordinal):
                return await till.ForwardAsync(setup, request.Method, path, request.Body, request.Header("If-None-Match"), ct)
                       ?? SelfOrderServer.Refuse(503, "offline", "Please order at the counter.");
            case ("POST", "exit"):
                ExitAsked?.Invoke(this, EventArgs.Empty);
                return new SmallHttpReply(204, "text/plain", []);
            default:
                return SmallHttpReply.Text(404, "Not found");
        }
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
