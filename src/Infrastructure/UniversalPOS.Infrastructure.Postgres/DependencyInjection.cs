using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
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
        services.AddScoped<UniversalPOS.Application.Sync.ICloudStockLog, CloudStockLog>();
        services.AddScoped<ICloudDeviceLogStore, CloudDeviceLogStore>();
        services.AddScoped<UniversalPOS.Application.Sync.ICloudPictureStore, CloudPictureStore>();
        services.TryAddSingleton<UniversalPOS.Application.Sync.IPictureShelf>(sp => new PictureShelf(sp.GetService<IConfiguration>()?["Pictures:Path"]));
        services.AddScoped<UniversalPOS.Application.Sync.ICloudStockHolds, CloudStockHolds>();
        services.AddScoped<UniversalPOS.Application.StoreOrders.ICloudStoreOrders, CloudStoreOrders>();
        services.AddScoped<ICloudDeviceStore, CloudDeviceStore>();
        services.AddScoped<IAccountStore, AccountStore>();
        services.AddScoped<UniversalPOS.Application.Abstractions.IServerErrorLog, ServerErrorLog>();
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
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalInventoryQueries, Portal.PortalInventoryQueries>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalDeliveryQueries, Portal.PortalDeliveryQueries>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalVisits, Portal.PortalVisits>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalCatalogStore, Portal.PortalCatalogStore>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalSupplierStore, Portal.PortalSupplierStore>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalStockStore, Portal.PortalStockStore>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalExpiryStore, Portal.PortalExpiryStore>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalTransferStore, Portal.PortalTransferStore>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalSerialStore, Portal.PortalSerialStore>();
        services.AddScoped<UniversalPOS.Application.Portal.IPortalStoreOrders, Portal.PortalStoreOrders>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalDraftStore, Portal.PortalDraftStore>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalDeviceLogs, Portal.PortalDeviceLogs>();
        return services;
    }

    /// <summary>Provider portal (Sprint 16): its own users and notes, and the provider functions. No access to clients' tables.</summary>
    public static IServiceCollection AddUniversalPosProviderData(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<Provider.ProviderDbContext>(o => Provider.ProviderDbContext.Configure(o, connectionString));
        services.AddScoped<UniversalPOS.Application.Abstractions.Provider.IProviderStore, Provider.ProviderStore>();
        return services;
    }

    /// <summary>
    /// One client's reports during a support visit, with the read-only login tm_visit. Only the queries that need no customers,
    /// staff or uploads work with it; PostgreSQL refuses the rest, and everything without the owner's running permission.
    /// </summary>
    public static IServiceCollection AddUniversalPosVisitData(this IServiceCollection services, string connectionString)
    {
        services.TryAddScoped<ITenantScope, TenantScope>();
        services.AddDbContext<CloudDbContext>((sp, o) => o
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new TenantSession(sp.GetRequiredService<ITenantScope>())));
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalQueries, Portal.PortalQueries>();
        services.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalReportQueries, Portal.PortalReportQueries>();
        return services;
    }
}
