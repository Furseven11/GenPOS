using System.Net.Http.Headers;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>Device side: <c>POST /api/sync/logs</c> with the signed body (Sprint 35). Token from <see cref="DeviceAuthHandler"/>.</summary>
public sealed class CloudDeviceLogClient(HttpClient http) : ICloudDeviceLogApi
{
    public Task<DeviceLogResponse> SendAsync(byte[] body, string signatureBase64, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return CloudRequests.SendAsync<DeviceLogResponse>(http, HttpMethod.Post, "api/sync/logs", content, cancellationToken,
            m => m.Headers.Add(DeviceSigning.PushSignatureHeader, signatureBase64));
    }
}
