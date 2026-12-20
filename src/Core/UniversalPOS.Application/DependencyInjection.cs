using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sync;

namespace UniversalPOS.Application;

public static class DependencyInjection
{
    /// <summary>Use cases that run on the device (MAUI app).</summary>
    public static IServiceCollection AddUniversalPosApplication(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton<IIdGenerator, GuidV7Generator>();
        services.AddScoped<CreateLocalBusinessHandler>();
        services.AddScoped<GetCurrentBusinessHandler>();
        return services;
    }

    /// <summary>Use cases that run only on the Cloud API.</summary>
    public static IServiceCollection AddUniversalPosServerApplication(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton<IIdGenerator, GuidV7Generator>();
        services.AddScoped<ReceivePushBatchHandler>();
        return services;
    }
}
