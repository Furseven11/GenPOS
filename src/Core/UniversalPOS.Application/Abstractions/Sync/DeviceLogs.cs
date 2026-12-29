using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Abstractions.Sync;

/// <summary>Device side: <c>POST /api/sync/logs</c>. Failures throw <see cref="Devices.CloudRequestException"/>; 404 is a server from before Sprint 35.</summary>
public interface ICloudDeviceLogApi
{
    /// <param name="body">The exact JSON bytes of the <see cref="DeviceLogRequest"/> (the signature covers them).</param>
    Task<DeviceLogResponse> SendAsync(byte[] body, string signatureBase64, CancellationToken cancellationToken = default);
}

/// <summary>Server side: the devices' logs. Lines are only ever added.</summary>
public interface ICloudDeviceLogStore
{
    /// <summary>Files the lines this business doesn't have yet.</summary>
    Task AddAsync(Guid tenantId, Guid branchId, Guid deviceId, IReadOnlyList<DeviceLogEntryDto> entries, DateTimeOffset receivedAt,
        CancellationToken cancellationToken = default);
}
