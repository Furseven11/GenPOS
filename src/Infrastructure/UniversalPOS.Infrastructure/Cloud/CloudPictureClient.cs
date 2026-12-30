using System.Net;
using System.Net.Http.Headers;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>Device side: <c>/api/sync/pictures</c> (docs/SPRINT-41.md). Token from <see cref="DeviceAuthHandler"/>.</summary>
public sealed class CloudPictureClient(HttpClient http) : ICloudPictureApi
{
    public Task<PictureSyncResponse> AskAsync(byte[] body, string signatureBase64, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<PictureSyncResponse>(http, HttpMethod.Post, "api/sync/pictures", Content(body, "application/json"), cancellationToken,
            m => m.Headers.Add(DeviceSigning.PushSignatureHeader, signatureBase64));

    public async Task<byte[]?> GetAsync(PictureKey picture, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(picture);
        try
        {
            using var response = await http.GetAsync(new Uri(Path(picture), UriKind.Relative), cancellationToken);
            return response.StatusCode switch
            {
                HttpStatusCode.NotFound => null,
                _ when response.IsSuccessStatusCode => await response.Content.ReadAsByteArrayAsync(cancellationToken),
                _ => throw new CloudRequestException(string.Empty, (int)response.StatusCode, "The cloud did not send the picture."),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new CloudRequestException("The cloud could not be reached. Check the internet connection and try again.", ex);
        }
    }

    public Task GiveAsync(PictureKey picture, byte[] content, string signatureBase64, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(picture);
        return CloudRequests.SendAsync<object>(http, HttpMethod.Put, Path(picture), Content(content, "image/jpeg"), cancellationToken,
            m => m.Headers.Add(DeviceSigning.PushSignatureHeader, signatureBase64));
    }

    private static string Path(PictureKey picture) => $"api/sync/pictures/{picture.ProductId}/{picture.Hash}";

    private static ByteArrayContent Content(byte[] body, string type)
    {
        ArgumentNullException.ThrowIfNull(body);
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return content;
    }
}
