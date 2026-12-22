using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>Device side of restore from the cloud (Sprint 10 Step 3c): <c>/api/sync/counters</c>. Token from <see cref="DeviceAuthHandler"/>.</summary>
public sealed class CloudCounterClient(HttpClient http) : ICloudCounterApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<CounterChoicesResponse> CountersAsync(CancellationToken cancellationToken = default) =>
        SendAsync<CounterChoicesResponse>(HttpMethod.Get, "api/sync/counters", cancellationToken);

    public Task<TakeOverResponse> ContinueAsync(Guid fromDeviceId, CancellationToken cancellationToken = default) =>
        SendAsync<TakeOverResponse>(HttpMethod.Post, $"api/sync/counters/{fromDeviceId}/continue", cancellationToken);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, CancellationToken ct)
    {
        if (http.BaseAddress is null)
        {
            throw new CloudRequestException(string.Empty, 0, "The cloud address is not configured on this device.");
        }

        HttpResponseMessage response;
        try
        {
            using var message = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            response = await http.SendAsync(message, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new CloudRequestException("The cloud could not be reached. Check the internet connection and try again.", ex);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new CloudRequestException(string.Empty, 502, "The cloud sent an empty answer.");
            }

            string? detail = null;
            try
            {
                using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                detail = doc.RootElement.TryGetProperty("detail", out var d) ? d.GetString() : null;
            }
            catch (JsonException)
            {
                // Not a ProblemDetails body: use the status code below.
            }

            throw new CloudRequestException(string.Empty, (int)response.StatusCode, detail ?? response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The cloud refused this device.",
                _ => $"The cloud refused the request ({(int)response.StatusCode}).",
            });
        }
    }
}
