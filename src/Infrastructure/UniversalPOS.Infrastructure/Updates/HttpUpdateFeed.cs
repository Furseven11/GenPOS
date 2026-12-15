using System.Net.Http.Json;
using System.Text.Json;
using UniversalPOS.Application.Updates;
using UniversalPOS.Contracts.Updates;

namespace UniversalPOS.Infrastructure.Updates;

/// <summary>GETs <c>manifest.json</c> (no cache, so a new release shows up at once).</summary>
public sealed class HttpUpdateFeed(HttpClient http) : IUpdateFeed
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<UpdateFeedResponse> GetManifestAsync(Uri manifestUrl, CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, manifestUrl);
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // 404 before the first release is uploaded counts as "nothing yet", like an outage: try again later.
                return new(UpdateFeedStatus.Unreachable, null, $"HTTP {(int)response.StatusCode}");
            }

            var manifest = await response.Content.ReadFromJsonAsync<UpdateManifest>(Json, cancellationToken);
            return manifest is null
                ? new(UpdateFeedStatus.Invalid, null, "Empty manifest.")
                : new(UpdateFeedStatus.Ok, manifest);
        }
        catch (JsonException ex)
        {
            return new(UpdateFeedStatus.Invalid, null, ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or NotSupportedException)
        {
            return new(UpdateFeedStatus.Unreachable, null, ex.GetType().Name);
        }
    }
}
