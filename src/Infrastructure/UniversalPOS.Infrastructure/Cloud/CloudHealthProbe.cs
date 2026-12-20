using System.Net.Http.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.System;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>Calls <c>GET api/health</c> on the configured Cloud API base URL.</summary>
public sealed class CloudHealthProbe(HttpClient http, IClock clock) : ICloudHealthProbe
{
    public async Task<CloudReachability> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (http.BaseAddress is null)
        {
            return new(CloudReachabilityState.NotConfigured, clock.UtcNow, "API base URL is not configured.");
        }

        try
        {
            using var response = await http.GetAsync(new Uri("api/health", UriKind.Relative), cancellationToken);
            var body = await response.Content.ReadFromJsonAsync<HealthResponse>(cancellationToken);
            return body is { IsHealthy: true }
                ? new(CloudReachabilityState.Reachable, clock.UtcNow)
                : new(CloudReachabilityState.ApiUnhealthy, clock.UtcNow, body?.Database);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            return new(CloudReachabilityState.Unreachable, clock.UtcNow, ex.GetType().Name);
        }
    }
}
