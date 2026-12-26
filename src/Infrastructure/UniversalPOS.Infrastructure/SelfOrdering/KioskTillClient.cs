using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Food.SelfOrdering;

namespace UniversalPOS.Infrastructure.SelfOrdering;

/// <summary>
/// The kiosk's connection to the till. It only ever talks to an address in a private network: these requests are not encrypted, so
/// they must not leave the store.
/// </summary>
public sealed class KioskTillClient(SelfOrderServerOptions options) : IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(4) })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 8 * 1024 * 1024,
    };

    /// <summary>"192.168.1.20" or "192.168.1.20:5190" as typed, checked and with the port.</summary>
    public Uri TillAddress(string? typed)
    {
        var parts = (typed ?? string.Empty).Trim().Split(':');
        var port = options.Port;
        if (parts.Length > 2 || parts[0].Count(c => c == '.') != 3 || !IPAddress.TryParse(parts[0], out var ip) || !SmallHttpServer.IsLocal(ip)
            || (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)))
        {
            throw new ValidationException("Type the till's address as it shows on the till, for example 192.168.1.20.");
        }

        return new Uri($"http://{ip}:{port.ToString(CultureInfo.InvariantCulture)}/");
    }

    public async Task<PairKioskResult> PairAsync(string? address, string? code, string? name, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(TillAddress(address), "kiosk/pair"))
        {
            Content = new StringContent(JsonSerializer.Serialize(new PairBody(code, name), SelfOrderServer.Json), Encoding.UTF8, "application/json"),
        };
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            if (response.IsSuccessStatusCode && JsonSerializer.Deserialize<PairKioskResult>(body, SelfOrderServer.Json) is { Key.Length: > 0 } result)
            {
                return result;
            }

            throw new ValidationException(JsonSerializer.Deserialize<RefusalBody>(body, SelfOrderServer.Json) is { Code: "invalid" } refusal ? refusal.Message
                : "Self-ordering is off on that till. Turn it on there first.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new ValidationException("The till did not answer. Check that both devices are on the same Wi-Fi, that self-ordering is on, and the address.", ex);
        }
        catch (JsonException ex)
        {
            throw new ValidationException("That address is not a till with this app.", ex);
        }
    }

    /// <summary>Passes one request on with the kiosk's key; null when the till can't be reached.</summary>
    internal async Task<SmallHttpReply?> ForwardAsync(KioskSetup setup, string method, string path, byte[] body, string? ifNoneMatch, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(TillAddress(setup.TillAddress), path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", setup.Key);
        if (ifNoneMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        }

        if (method == "POST")
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            var headers = new List<(string, string)>();
            if (response.Headers.ETag?.Tag is { } tag)
            {
                headers.Add(("ETag", tag));
            }

            if (response.Headers.CacheControl?.ToString() is { Length: > 0 } cache)
            {
                headers.Add(("Cache-Control", cache));
            }

            var type = response.Content.Headers.ContentType?.MediaType is "image/jpeg" or "image/png" ? response.Content.Headers.ContentType.MediaType : "application/json";
            return new SmallHttpReply((int)response.StatusCode, type, await response.Content.ReadAsByteArrayAsync(cancellationToken), headers);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();
}
