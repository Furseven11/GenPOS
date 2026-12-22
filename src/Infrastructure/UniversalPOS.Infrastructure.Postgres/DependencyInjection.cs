using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
        services.TryAddScoped<ITenantScope, TenantScope>();
        services.AddDbContext<CloudDbContext>((sp, o) => o
            .UseNpgsql(connectionString, npg => npg.MigrationsHistoryTable("__ef_migrations_history", CloudDbContext.PlatformSchema))
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new TenantSession(sp.GetRequiredService<ITenantScope>())));
        services.AddScoped<ISyncInboxStore, SyncInboxStore>();
        services.AddScoped<ICloudInboxProcessing, CloudInboxProcessing>();
        services.AddScoped<UniversalPOS.Application.Sync.ICloudMasterPull, CloudMasterPull>();
        services.AddScoped<UniversalPOS.Application.Sync.ICloudTerminalStore, CloudTerminalStore>();
        services.AddScoped<UniversalPOS.Application.Sync.ICloudTransferStore, CloudTransferStore>();
        services.AddScoped<UniversalPOS.Application.Sync.ICloudGadgetStore, CloudGadgetStore>();
        services.AddScoped<ICloudDeviceStore, CloudDeviceStore>();
        services.AddScoped<IAccountStore, AccountStore>();
        return services;
    }

    /// <summary>Owner portal (Sprint 10 Step 2): cloud tables for reading plus the portal user/audit store.</summary>
    public static IServiceCollection AddUniversalPosPortalData(this IServiceCollection services, string connectionString)
    {
        services.AddUniversalPosPostgres(connectionString);
        services.AddDbContext<Portal.PortalIdentityDbContext>((sp, o) => o
            .UseNpgsql(connectionString, npg => npg.MigrationsHistoryTable("__ef_migrations_history", Portal.PortalIdentityDbContext.Schema))
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new TenantSession(sp.GetRequiredService<ITenantScope>(), identityStore: true)));
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalQueries, Portal.PortalQueries>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalAuditLog, Portal.PortalAuditLog>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalReportQueries, Portal.PortalReportQueries>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalCatalogStore, Portal.PortalCatalogStore>();
        return services;
    }
}
