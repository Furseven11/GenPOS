using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Infrastructure.Postgres.Devices;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Sync;

namespace UniversalPOS.Infrastructure.Postgres;

public static class DependencyInjection
{
    public static IServiceCollection AddUniversalPosPostgres(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.AddDbContext<CloudDbContext>(o => o
            .UseNpgsql(connectionString, npg => npg.MigrationsHistoryTable("__ef_migrations_history", CloudDbContext.PlatformSchema))
            .UseSnakeCaseNamingConvention());
        services.AddScoped<ISyncInboxStore, SyncInboxStore>();
        services.AddScoped<ICloudInboxProcessing, CloudInboxProcessing>();
        services.AddScoped<ICloudDeviceStore, CloudDeviceStore>();
        return services;
    }
}
