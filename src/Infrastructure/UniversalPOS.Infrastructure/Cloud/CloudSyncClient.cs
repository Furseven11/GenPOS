using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>Device side: <c>POST /api/sync/push</c> with the signed body (Sprint 10). The token comes from <see cref="DeviceAuthHandler"/>.</summary>
public sealed class CloudSyncClient(HttpClient http) : ICloudSyncApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<PushBatchResponse> PushAsync(byte[] body, string signatureBase64, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (http.BaseAddress is null)
        {
            throw new CloudRequestException(string.Empty, 0, "The cloud address is not configured on this device.");
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri("api/sync/push", UriKind.Relative))
        {
            Content = new ByteArrayContent(body),
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        message.Headers.Add(DeviceSigning.PushSignatureHeader, signatureBase64);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(message, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new CloudRequestException("The cloud could not be reached. Check the internet connection; records stay on this device and are sent later.", ex);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadFromJsonAsync<PushBatchResponse>(Json, cancellationToken)
                       ?? throw new CloudRequestException(string.Empty, 502, "The cloud sent an empty answer.");
            }

            string type = string.Empty;
            string? detail = null;
            try
            {
                using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                detail = doc.RootElement.TryGetProperty("detail", out var d) ? d.GetString() : null;
            }
            catch (JsonException)
            {
                // Not a ProblemDetails body (e.g. a proxy error page): use the status code below.
            }

            throw new CloudRequestException(type, (int)response.StatusCode, detail ?? response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => "The cloud is busy. The upload will try again shortly.",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The cloud refused this device.",
                HttpStatusCode.RequestEntityTooLarge => "The upload was too large for the cloud.",
                _ => $"The cloud refused the upload ({(int)response.StatusCode}).",
            });
        }
    }

    public async Task<PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default)
    {
        if (http.BaseAddress is null)
        {
            throw new CloudRequestException(string.Empty, 0, "The cloud address is not configured on this device.");
        }

        var path = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/sync/pull?after={after}&max={max}");
        HttpResponseMessage response;
        try
        {
            response = await http.GetAsync(new Uri(path, UriKind.Relative), cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new CloudRequestException("The cloud could not be reached. Products and prices from the cloud are downloaded later.", ex);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadFromJsonAsync<PullResponse>(Json, cancellationToken)
                       ?? throw new CloudRequestException(string.Empty, 502, "The cloud sent an empty answer.");
            }

            throw new CloudRequestException(string.Empty, (int)response.StatusCode, response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => "The cloud is busy. The download will try again shortly.",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The cloud refused this device.",
                _ => $"The cloud refused the download ({(int)response.StatusCode}).",
            });
        }
    }
}
