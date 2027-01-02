using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Infrastructure.Cloud;
using UniversalPOS.Application.Updates;
using UniversalPOS.Infrastructure.Security;
using UniversalPOS.Infrastructure.Updates;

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
    public static IServiceCollection AddUniversalPosCloudClient(this IServiceCollection services, Uri? apiBaseUrl, string? appVersion = null)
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

        // Upload (Sprint 10): the access token is added by DeviceAuthHandler; a long history goes in 100-event batches.
        services.AddHttpClient<ICloudSyncApi, CloudSyncClient>(c =>
        {
            c.BaseAddress = apiBaseUrl;
            c.Timeout = TimeSpan.FromSeconds(60);
            if (!string.IsNullOrWhiteSpace(appVersion))
            {
                c.DefaultRequestHeaders.TryAddWithoutValidation(Contracts.Devices.DeviceSigning.AppVersionHeader, appVersion);
            }
        }).AddHttpMessageHandler<DeviceAuthHandler>();
        services.AddHttpClient<ICloudCounterApi, CloudCounterClient>(c =>
        {
            c.BaseAddress = apiBaseUrl;
            c.Timeout = TimeSpan.FromSeconds(30);
        }).AddHttpMessageHandler<DeviceAuthHandler>();
        services.AddHttpClient<ICloudGadgetApi, CloudGadgetClient>(c =>
        {
            c.BaseAddress = apiBaseUrl;
            c.Timeout = TimeSpan.FromSeconds(30);
        }).AddHttpMessageHandler<DeviceAuthHandler>();
        services.AddHttpClient<ICloudStockApi, CloudStockClient>(c =>
        {
            c.BaseAddress = apiBaseUrl;
            c.Timeout = CloudStockClient.Timeout;
        }).AddHttpMessageHandler<DeviceAuthHandler>();
        services.AddHttpClient<ILastPieceDecider, CloudStockClient>(c =>
        {
            c.BaseAddress = apiBaseUrl;
            c.Timeout = TimeSpan.FromSeconds(15);
        }).AddHttpMessageHandler<DeviceAuthHandler>();
        services.AddHttpClient<ICloudTransferApi, CloudTransferClient>(c =>
        {
            c.BaseAddress = apiBaseUrl;
            c.Timeout = TimeSpan.FromSeconds(30);
        }).AddHttpMessageHandler<DeviceAuthHandler>();
        services.AddHttpClient<ICloudDeviceLogApi, CloudDeviceLogClient>(c =>
        {
            c.BaseAddress = apiBaseUrl;
            c.Timeout = TimeSpan.FromSeconds(30);
        }).AddHttpMessageHandler<DeviceAuthHandler>();
        services.AddHttpClient<UniversalPOS.Application.Sync.ICloudPictureApi, CloudPictureClient>(c =>
        {
            c.BaseAddress = apiBaseUrl;
            c.Timeout = TimeSpan.FromSeconds(30);
        }).AddHttpMessageHandler<DeviceAuthHandler>();
        services.AddHttpClient<CloudPhoneMenuClient>(c =>
        {
            c.BaseAddress = apiBaseUrl;
            c.Timeout = CloudPhoneMenuClient.Timeout;
        }).AddHttpMessageHandler<DeviceAuthHandler>();
        services.AddHttpClient<CloudStoreOrderClient>(c =>
        {
            c.BaseAddress = apiBaseUrl;
            c.Timeout = CloudStoreOrderClient.Timeout;
        }).AddHttpMessageHandler<DeviceAuthHandler>();
        return services;
    }

    /// <summary>Self-ordering (docs/SPRINT-19.md): the till's server, and what a kiosk needs to use it. Nothing listens until it is started.</summary>
    public static IServiceCollection AddUniversalPosSelfOrdering(this IServiceCollection services, SelfOrdering.SelfOrderServerOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton<SelfOrdering.SelfOrderServer>();
        services.AddSingleton<StoreOrders.StoreOrderConnection>();
        services.AddSingleton<SelfOrdering.KioskTillClient>();
        services.AddSingleton<SelfOrdering.KioskGateway>();
        return services;
    }

    /// <summary>
    /// App update check: reads the manifest and downloads installers (docs/DEVELOPMENT.md §6c).
    /// No retries here: the app checks again on its own schedule.
    /// </summary>
    public static IServiceCollection AddUniversalPosUpdates(this IServiceCollection services, UpdateFeedOptions options)
    {
        services.AddSingleton(options);
        services.AddTransient<UpdateChecker>();
        services.AddHttpClient<IUpdateFeed, HttpUpdateFeed>(c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddHttpClient<IUpdatePackageDownloader, HttpUpdatePackageDownloader>(c => c.Timeout = TimeSpan.FromMinutes(15));
        return services;
    }
}
