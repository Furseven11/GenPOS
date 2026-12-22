using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Abstractions.Sync;

/// <summary>
/// Device side of stock transfers between stores (Sprint 13). Failures throw <see cref="Devices.CloudRequestException"/>;
/// status 404 means the server doesn't have it (an older server, or a transfer it has not received yet).
/// </summary>
public interface ICloudTransferApi
{
    /// <summary>What happened to the transfers this store sends or receives (<c>GET /api/sync/pull/transfers</c>).</summary>
    Task<PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default);

    /// <summary>Asks the server to call a transfer off; it says no (409) once the other store has received it.</summary>
    Task<CancelTransferResponse> CancelAsync(Guid transferId, CancelTransferRequest request, CancellationToken cancellationToken = default);
}
