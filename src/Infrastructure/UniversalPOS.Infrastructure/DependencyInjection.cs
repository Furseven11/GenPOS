using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Sync;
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
        services.AddSingleton<ISyncService, NotConfiguredSyncService>();
        return services;
    }
}
