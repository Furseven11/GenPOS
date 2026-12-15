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

    public SoftwareDeviceKeyStore Keys { get; } = new();

    public CloudDeviceClient Api { get; }

    public HttpClient Http => _http;

    public static async Task<string> CreateCodeAsync(ApiFactory factory, ActivationCodeKind kind, string? tenant = null, string? branch = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var created = await scope.ServiceProvider.GetRequiredService<CreateActivationCodeHandler>().HandleAsync(kind, tenant, branch);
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
        var unsigned = new EnrolDeviceRequest(code, new DeviceInfoDto(DeviceId, "Counter 1", "Android", "0.2.0"), business, publicKey, "");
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
