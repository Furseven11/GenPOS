using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Abstractions.Sync;

/// <summary>
/// Device side of Computers and gadgets (Sprint 14). Failures throw <see cref="Devices.CloudRequestException"/>; status 404 on the
/// download means a server from before this module.
/// </summary>
public interface ICloudGadgetApi
{
    /// <summary>Serials, quotations, jobs, reservations and installments of this store (<c>GET /api/sync/pull/store</c>).</summary>
    Task<PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default);

    /// <summary>A serial in any store of the business (<c>GET /api/sync/serials</c>).</summary>
    Task<SerialLookupResponse> FindSerialAsync(string serial, CancellationToken cancellationToken = default);
}
