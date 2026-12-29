using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Food.SelfOrdering;

namespace UniversalPOS.Infrastructure.SelfOrdering;

/// <summary>
/// The kiosk's connection to the till. Every message is encrypted with the kiosk's own key (<see cref="KioskSeal"/>), and it only ever
/// talks to an address in a private network.
/// </summary>
public sealed class KioskTillClient(SelfOrderServerOptions options) : IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(4) })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 8 * 1024 * 1024,
    };

    /// <summary>The till's round, as it last told us. Not a secret; wrong at first, and then the till says so.</summary>
    private volatile byte[] _round = new byte[TillRound.Length];

    /// <summary>A kiosk that was removed must not look like an intruder because its page asks for the menu and every photo.</summary>
    private const int AskAgainAfter = 20_000;
    private volatile Refused? _refused;

    private sealed record Refused(Guid Kiosk, long At);

    /// <summary>"192.168.1.20" or "192.168.1.20:5190" as typed, checked and with the port.</summary>
    public Uri TillAddress(string? typed)
    {
        var parts = (typed ?? string.Empty).Trim().Split(':');
        var port = options.Port;
        if (parts.Length > 2 || parts[0].Count(c => c == '.') != 3 || !IPAddress.TryParse(parts[0], out var ip) || !SmallHttpServer.IsLocal(ip)
            || (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)))
        {
            throw new ValidationException("Type the counter's address as it shows on the counter, for example 192.168.1.20.");
        }

        return new Uri($"http://{ip}:{port.ToString(CultureInfo.InvariantCulture)}/");
    }

    /// <summary>Makes this device a kiosk of the till. The code itself is never sent: only a till that made it can read the request.</summary>
    public async Task<PairKioskResult> PairAsync(string? address, string? code, string? name, CancellationToken cancellationToken = default)
    {
        var target = new Uri(TillAddress(address), "kiosk/pair");
        var key = await Task.Run(() => KioskPairing.KeyFor(code), cancellationToken); // slow on purpose
        var message = KioskSeal.Seal(key, SelfOrderServer.PairRequest, new SealedHead(), JsonSerializer.SerializeToUtf8Bytes(new PairBody(code, name), SelfOrderServer.Json));
        if (await SendAsync(target, message, cancellationToken) is not { } answer)
        {
            throw new ValidationException("The counter did not answer. Check that both devices are on the same Wi-Fi, that self-ordering is on, and the address.");
        }

        try
        {
            if (answer.Status != 200 || KioskSeal.Open(key, [.. SelfOrderServer.PairReply, .. message.AsSpan(0, KioskSeal.NonceLength)], answer.Body) is not { } opened)
            {
                throw new ValidationException("The code is not right or is too old. Get a new code on the counter.");
            }

            if (opened.Head.Status == 200 && JsonSerializer.Deserialize<PairKioskResult>(opened.Body, SelfOrderServer.Json) is { Key.Length: > 0 } result)
            {
                return result;
            }

            throw new ValidationException(JsonSerializer.Deserialize<RefusalBody>(opened.Body, SelfOrderServer.Json) is { Code: "invalid" } refusal ? refusal.Message
                : "Self-ordering is off or paused on that counter. Turn it on there first.");
        }
        catch (JsonException ex)
        {
            throw new ValidationException("That address is not a till with this app.", ex);
        }
    }

    /// <summary>Passes one request on, sealed with the kiosk's key; null when the till can't be reached or its answer can't be trusted.</summary>
    internal async Task<SmallHttpReply?> ForwardAsync(KioskSetup setup, string method, string path, byte[] body, string? ifNoneMatch, CancellationToken cancellationToken)
    {
        if (setup.KioskId == Guid.Empty || (_refused is { } refused && refused.Kiosk == setup.KioskId && Environment.TickCount64 - refused.At < AskAgainAfter))
        {
            return Unpaired; // set up by a test version from before the encryption, or the till just said so
        }

        var target = new Uri(TillAddress(setup.TillAddress), $"kiosk/{setup.KioskId:N}");
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var round = _round;
            var keys = new KioskKeys(setup.KioskId, setup.Key, round);
            var message = keys.SealRequest(new SealedHead(method, path, ifNoneMatch), body);
            if (await SendAsync(target, [.. round, .. message], cancellationToken) is not { } answer)
            {
                return null;
            }

            if (answer is { Status: 412, Body.Length: TillRound.Length })
            {
                _round = answer.Body; // the till started again: the same request once more, nothing was done with it
                continue;
            }

            if (answer.Status == 401)
            {
                _refused = new Refused(setup.KioskId, Environment.TickCount64);
                return Unpaired;
            }

            if (answer.Status != 200 || keys.OpenReply(message.AsSpan(0, KioskSeal.NonceLength), answer.Body) is not { } opened)
            {
                return null; // not from our till, or changed on the way
            }

            var headers = new List<(string, string)>();
            if (opened.Head.ETag is { } tag)
            {
                headers.Add(("ETag", tag));
            }

            if (opened.Head.Cache is { } cache)
            {
                headers.Add(("Cache-Control", cache));
            }

            return new SmallHttpReply(opened.Head.Status, opened.Head.Type is "image/jpeg" or "image/png" ? opened.Head.Type : "application/json", opened.Body, headers);
        }

        return null;
    }

    private static SmallHttpReply Unpaired => SelfOrderServer.Refuse(401, "unpaired", "Please order at the counter.");

    private async Task<(int Status, byte[] Body)?> SendAsync(Uri target, byte[] message, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = new ByteArrayContent(message) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(SelfOrderServer.Sealed);
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            return ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync(cancellationToken));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();
}
