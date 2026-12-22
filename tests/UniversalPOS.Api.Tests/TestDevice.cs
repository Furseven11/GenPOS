using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Devices;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Cloud;
using UniversalPOS.Infrastructure.Security;

namespace UniversalPOS.Api.Tests;

/// <summary>A simulated device: software key, the real device HTTP client, against the in-memory test server.</summary>
internal sealed class TestDevice : IDisposable
{
    private readonly HttpClient _http;

    public TestDevice(ApiFactory factory)
    {
        _http = factory.CreateClient();
        Api = new CloudDeviceClient(_http);
    }

    public Guid DeviceId { get; } = Guid.CreateVersion7();

    /// <summary>Null = an app before 0.23.0, which doesn't send it.</summary>
    public string? HardwareHash { get; set; }

    public SoftwareDeviceKeyStore Keys { get; } = new();

    public CloudDeviceClient Api { get; }

    public HttpClient Http => _http;

    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>POST /api/sync/push with the body signed by this device's key (Sprint 10).</summary>
    public async Task<HttpResponseMessage> PushAsync(HttpClient client, UniversalPOS.Contracts.Sync.PushBatchRequest batch, string? signature = null)
    {
        var body = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(batch, Json);
        signature ??= Convert.ToBase64String(await Keys.SignAsync(DeviceSigning.PushPayload(body)));
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/sync/push") { Content = content };
        message.Headers.Add(DeviceSigning.PushSignatureHeader, signature);
        return await client.SendAsync(message);
    }

    public static async Task<string> CreateCodeAsync(ApiFactory factory, ActivationCodeKind kind, string? tenant = null, string? branch = null,
        string? plan = null)
    {
        await using var scope = factory.SupportScope();
        var created = await scope.ServiceProvider.GetRequiredService<CreateActivationCodeHandler>().HandleAsync(kind, tenant, branch, planCode: plan);
        return created.Code;
    }

    public static BusinessSnapshotDto NewBusiness(string? code = null)
    {
        var suffix = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        return new BusinessSnapshotDto(Guid.CreateVersion7(), code ?? $"BIZ-{suffix}", "Test Mart", Guid.CreateVersion7(), "Test Mart Inc.",
            "Test Mart", "PHP", "Asia/Manila", Guid.CreateVersion7(), "MAIN", "Main Store", null, "Asia/Manila");
    }

    public async Task<EnrolDeviceRequest> SignedRequestAsync(string code, BusinessSnapshotDto? business)
    {
        var publicKey = await Keys.CreateKeyAsync();
        var unsigned = new EnrolDeviceRequest(code, new DeviceInfoDto(DeviceId, "Counter 1", "Android", "0.2.0", HardwareHash), business, publicKey, "");
        var signature = await Keys.SignAsync(DeviceSigning.EnrolmentPayload(unsigned));
        return unsigned with { Signature = Convert.ToBase64String(signature) };
    }

    public async Task<EnrolDeviceResponse> EnrolAsync(string code, BusinessSnapshotDto? business) =>
        await Api.EnrolAsync(await SignedRequestAsync(code, business));

    public async Task<TokenResponse> RefreshAsync(string refreshToken)
    {
        var nonce = await Api.GetNonceAsync(DeviceId);
        var signature = await Keys.SignAsync(DeviceSigning.RefreshPayload(DeviceId, nonce.Nonce));
        return await Api.RefreshAsync(new RefreshTokenRequest(DeviceId, refreshToken, nonce.Nonce, Convert.ToBase64String(signature)));
    }

    public void Dispose()
    {
        _http.Dispose();
        Keys.Dispose();
    }
}
