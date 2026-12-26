using UniversalPOS.Contracts.SelfOrdering;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>The till's side of the QR menu over the internet. Token from <see cref="DeviceAuthHandler"/>.</summary>
public sealed class CloudPhoneMenuClient(HttpClient http)
{
    /// <summary>Longer than the server lets a till wait.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(40);

    /// <summary>The address customers open, or null while no server is set up on this device.</summary>
    public string? LinkFor(Guid deviceId, string token) => http.BaseAddress is { } server ? new Uri(server, $"api/m/{deviceId:N}/{token}/").ToString() : null;

    public Task<TillPollResponse> PollAsync(TillPollRequest request, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<TillPollResponse>(http, HttpMethod.Post, "api/selforder/till", request, cancellationToken);
}
