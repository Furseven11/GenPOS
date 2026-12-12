using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Infrastructure.Cloud;

namespace UniversalPOS.Infrastructure;

public static class DependencyInjection
{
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
