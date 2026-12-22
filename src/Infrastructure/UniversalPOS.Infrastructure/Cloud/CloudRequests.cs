using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using UniversalPOS.Application.Devices;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>One JSON request to the Cloud API, with every failure turned into a <see cref="CloudRequestException"/>.</summary>
internal static class CloudRequests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<T> SendAsync<T>(HttpClient http, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        if (http.BaseAddress is null)
        {
            throw new CloudRequestException(string.Empty, 0, "The cloud address is not configured on this device.");
        }

        HttpResponseMessage response;
        try
        {
            using var message = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            message.Content = body is null ? null : JsonContent.Create(body, body.GetType(), options: Json);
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
