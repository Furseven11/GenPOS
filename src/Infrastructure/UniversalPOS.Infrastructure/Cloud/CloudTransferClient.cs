using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>Device side of stock transfers between stores (Sprint 13). Token from <see cref="DeviceAuthHandler"/>.</summary>
public sealed class CloudTransferClient(HttpClient http) : ICloudTransferApi
{
    public Task<PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<PullResponse>(http, HttpMethod.Get,
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/sync/pull/transfers?after={after}&max={max}"), null, cancellationToken);

    public Task<CancelTransferResponse> CancelAsync(Guid transferId, CancelTransferRequest request, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<CancelTransferResponse>(http, HttpMethod.Post, $"api/sync/transfers/{transferId}/cancel", request, cancellationToken);
}
