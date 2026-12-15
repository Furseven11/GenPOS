using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Infrastructure.Cloud;
using UniversalPOS.Infrastructure.Security;

namespace UniversalPOS.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Services shared by the app and the server (credential hashing).</summary>
    public static IServiceCollection AddUniversalPosSecurity(this IServiceCollection services)
    {
        services.AddSingleton<ICredentialHasher, IdentityCredentialHasher>();
        services.AddSingleton<IDeviceSignatureVerifier, EcdsaDeviceSignatureVerifier>();
        return services;
    }

    /// <summary>HTTP clients for talking to the Cloud API from a device.</summary>
    public static IServiceCollection AddUniversalPosCloudClient(this IServiceCollection services, Uri? apiBaseUrl)
    {
        services.AddHttpClient<ICloudHealthProbe, CloudHealthProbe>(c =>
        {
            c.BaseAddress = apiBaseUrl;
            c.Timeout = TimeSpan.FromSeconds(5);
        });
        services.AddHttpClient<ICloudDeviceApi, CloudDeviceClient>(c =>
        {
            c.BaseAddress = apiBaseUrl;
            c.Timeout = TimeSpan.FromSeconds(20);
        });
        services.AddTransient<DeviceAuthHandler>();
        services.AddSingleton<ISyncService, NotConfiguredSyncService>();
        return services;
    }
}
