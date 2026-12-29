using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using UniversalPOS.Application.Devices;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>One JSON request to the Cloud API, with every failure turned into a <see cref="CloudRequestException"/>.</summary>
internal static class CloudRequests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<T> SendAsync<T>(HttpClient http, HttpMethod method, string path, object? body, CancellationToken ct,
        Action<HttpRequestMessage>? prepare = null)
    {
        if (http.BaseAddress is null)
        {
            throw new CloudRequestException(string.Empty, 0, "The cloud address is not configured on this device.");
        }

        HttpResponseMessage response;
        try
        {
            using var message = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            message.Content = body is null ? null : body as HttpContent ?? JsonContent.Create(body, body.GetType(), options: Json);
            prepare?.Invoke(message);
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
                return await ReadAsync<T>(response, ct);
            }

            var (_, detail) = await ReadProblemAsync(response, ct);
            throw new CloudRequestException(string.Empty, (int)response.StatusCode, detail ?? response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The cloud refused this device.",
                _ => $"The cloud refused the request ({(int)response.StatusCode}).",
            });
        }
    }

    /// <summary>The answer of a request that went well. Hotel, mall and guest Wi-Fi answer every address with their own sign-in page.</summary>
    public static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new CloudRequestException(string.Empty, 502, "The cloud sent an empty answer.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw new CloudRequestException(
                "The internet connection answered with something other than the cloud. If this Wi-Fi has a sign-in page, open it in a browser first, then try again.", ex);
        }
    }

    /// <summary>The type and the text of a refusal; nothing when the answer is not the cloud's own (a proxy's error page).</summary>
    public static async Task<(string Type, string? Detail)> ReadProblemAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? (Text(doc.RootElement, "type") ?? string.Empty, Text(doc.RootElement, "detail")) : (string.Empty, null);
        }
        catch (JsonException)
        {
            return (string.Empty, null);
        }

        static string? Text(JsonElement root, string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
