using System.Globalization;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>Device side of Computers and gadgets (Sprint 14). Token from <see cref="DeviceAuthHandler"/>.</summary>
public sealed class CloudGadgetClient(HttpClient http) : ICloudGadgetApi
{
    public Task<PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<PullResponse>(http, HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"api/sync/pull/store?after={after}&max={max}"),
            null, cancellationToken);

    public Task<SerialLookupResponse> FindSerialAsync(string serial, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<SerialLookupResponse>(http, HttpMethod.Get, "api/sync/serials?serial=" + Uri.EscapeDataString(serial), null, cancellationToken);
}
