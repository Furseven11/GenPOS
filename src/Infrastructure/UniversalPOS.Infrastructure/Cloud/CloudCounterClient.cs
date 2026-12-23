using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>Device side of restore from the cloud (Sprint 10 Step 3c): <c>/api/sync/counters</c>. Token from <see cref="DeviceAuthHandler"/>.</summary>
public sealed class CloudCounterClient(HttpClient http) : ICloudCounterApi
{
    public Task<CounterChoicesResponse> CountersAsync(CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<CounterChoicesResponse>(http, HttpMethod.Get, "api/sync/counters", null, cancellationToken);

    public Task<TakeOverResponse> ContinueAsync(Guid fromDeviceId, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<TakeOverResponse>(http, HttpMethod.Post, $"api/sync/counters/{fromDeviceId}/continue", null, cancellationToken);
}
