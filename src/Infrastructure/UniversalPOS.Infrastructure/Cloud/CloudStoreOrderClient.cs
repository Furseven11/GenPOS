using System.Text.Json;
using UniversalPOS.Contracts.SelfOrdering;
using UniversalPOS.Contracts.StoreOrders;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>The ordering counter's side of QR orders (docs/SPRINT-48.md). Token from <see cref="DeviceAuthHandler"/>.</summary>
public sealed class CloudStoreOrderClient(HttpClient http)
{
    /// <summary>Longer than the server lets a counter wait.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(40);

    public Task<TillPollResponse> PollAsync(StoreTillPollRequest request, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<TillPollResponse>(http, HttpMethod.Post, "api/storeorders/till", request, cancellationToken);

    public Task HoldsAsync(StoreHoldsRequest request, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<JsonElement>(http, HttpMethod.Put, "api/storeorders/holds", request, cancellationToken);
}
