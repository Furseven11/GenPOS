using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Devices;
using UniversalPOS.Contracts.Devices;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>Device side: calls the Cloud API's device endpoints and turns ProblemDetails into <see cref="CloudRequestException"/>.</summary>
public sealed class CloudDeviceClient(HttpClient http) : ICloudDeviceApi
{
    public Task<EnrolDeviceResponse> EnrolAsync(EnrolDeviceRequest request, CancellationToken cancellationToken = default) =>
        PostAsync<EnrolDeviceResponse>("api/devices/enrol", request, cancellationToken);

    public Task<TokenNonceResponse> GetNonceAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        PostAsync<TokenNonceResponse>("api/devices/token/nonce", new TokenNonceRequest(deviceId), cancellationToken);

    public Task<TokenResponse> RefreshAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default) =>
        PostAsync<TokenResponse>("api/devices/token", request, cancellationToken);

    public Task<DeviceStatusResponse> GetStatusAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetAsync<DeviceStatusResponse>("api/devices/me", accessToken, cancellationToken);

    public Task<SignedLicence> GetLicenceAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetAsync<SignedLicence>("api/devices/licence", accessToken, cancellationToken);

    private async Task<T> GetAsync<T>(string path, string accessToken, CancellationToken ct)
    {
        EnsureConfigured();
        using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await SendAsync<T>(message, ct);
    }

    private async Task<T> PostAsync<T>(string path, object body, CancellationToken ct)
    {
        EnsureConfigured();
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(body) };
        return await SendAsync<T>(message, ct);
    }

    private async Task<T> SendAsync<T>(HttpRequestMessage message, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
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
                return await response.Content.ReadFromJsonAsync<T>(ct)
                       ?? throw new CloudRequestException(string.Empty, 502, "The cloud sent an empty answer.");
            }

            var (type, detail) = await ReadProblemAsync(response, ct);
            throw new CloudRequestException(type, (int)response.StatusCode, detail ?? response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => "Too many attempts. Wait a minute and try again.",
                HttpStatusCode.Unauthorized => "The cloud refused this device.",
                _ => $"The cloud refused the request ({(int)response.StatusCode}).",
            });
        }
    }

    private static async Task<(string Type, string? Detail)> ReadProblemAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var root = doc.RootElement;
            return (root.TryGetProperty("type", out var t) ? t.GetString() ?? string.Empty : string.Empty,
                root.TryGetProperty("detail", out var d) ? d.GetString() : null);
        }
        catch (JsonException)
        {
            return (string.Empty, null);
        }
    }

    private void EnsureConfigured()
    {
        if (http.BaseAddress is null)
        {
            throw new CloudRequestException(string.Empty, 0, "The cloud address is not configured on this device.");
        }
    }
}

/// <summary>
/// Adds the device access token to requests and retries once with a refreshed token on 401.
/// For the sync client (Phase 6) and any other authenticated device call.
/// </summary>
public sealed class DeviceAuthHandler(DeviceTokenProvider tokens) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var token = await tokens.GetAccessTokenAsync(false, cancellationToken)
                    ?? throw new CloudRequestException(string.Empty, 401, "This device is not linked to a cloud account.");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await base.SendAsync(request, cancellationToken);
        // A one-shot stream body can't be sent twice; buffered and JSON bodies can.
        if (response.StatusCode != HttpStatusCode.Unauthorized || request.Content is StreamContent)
        {
            return response;
        }

        response.Dispose();
        token = await tokens.GetAccessTokenAsync(true, cancellationToken)
                ?? throw new CloudRequestException(string.Empty, 401, "This device is not linked to a cloud account.");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await base.SendAsync(request, cancellationToken);
    }
}
