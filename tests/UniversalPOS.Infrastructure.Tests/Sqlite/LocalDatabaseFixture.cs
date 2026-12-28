using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application;
using UniversalPOS.Application.Identity;
using UniversalPOS.Infrastructure;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Sqlite;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Security;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>A real encrypted SQLite file in a temp folder, wired exactly as the app wires it.</summary>
internal sealed class LocalDatabase : IAsyncDisposable
{
    private LocalDatabase(string directory, ServiceProvider services, InMemoryLocalKeyStore keys)
    {
        Directory = directory;
        Services = services;
        Keys = keys;
    }

    public const string OwnerUsername = "owner";
    public const string OwnerPin = "135790";
    public const string OwnerPassword = "owner-password-1";

    public string Directory { get; }

    public string DatabasePath => Path.Combine(Directory, "universalpos.db");

    public ServiceProvider Services { get; }

    public InMemoryLocalKeyStore Keys { get; }

    public static async Task<LocalDatabase> CreateAsync(
        string? directory = null,
        InMemoryLocalKeyStore? keys = null,
        Action<IServiceCollection>? configure = null)
    {
        directory ??= Path.Combine(Path.GetTempPath(), "upos-tests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        keys ??= new InMemoryLocalKeyStore();

        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddUniversalPosApplication();
        services.AddUniversalPosSecurity();
        services.AddUniversalPosCloudClient(null);
        services.AddTransient<UniversalPOS.Application.Abstractions.Sync.ICloudTransferApi, NoTransfersApi>();
        services.AddTransient<UniversalPOS.Application.Abstractions.Sync.ICloudStockApi, NoStockApi>();
        services.AddTransient<UniversalPOS.Application.Abstractions.Sync.ICloudGadgetApi, NoGadgetsApi>();
        services.AddSingleton<UniversalPOS.Application.Abstractions.Devices.IDeviceKeyStore, UniversalPOS.Infrastructure.Security.SoftwareDeviceKeyStore>();
        services.AddSingleton<UniversalPOS.Application.Abstractions.Devices.IDeviceCredentialVault, UniversalPOS.Infrastructure.Security.InMemoryDeviceCredentialVault>();
        services.AddUniversalPosSqlite(new SqliteDatabaseOptions { DatabasePath = Path.Combine(directory, "universalpos.db") });
        services.AddSingleton<ILocalKeyStore>(keys);
        configure?.Invoke(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        return new LocalDatabase(directory, provider, keys);
    }

    public async Task<CreateLocalBusinessResult> CreateBusinessAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CreateLocalBusinessHandler>().HandleAsync(
            new CreateLocalBusinessCommand("ACME", "Acme Trading Inc.", "Acme Mart", "MAIN", "Main Store", null,
                "Counter 1", DevicePlatform.Android, "0.1.0",
                new FirstUserInput(OwnerUsername, "Olivia Owner", OwnerPin, OwnerPassword)));
    }

    /// <summary>Outbox rows a new business writes: identity rows, catalog configuration and the built-in lists (S8b).</summary>
    public static int NewBusinessOutboxCount { get; } = 30 + Domain.Catalog.BuiltInCatalog.ExtraUnits.Count
        + Domain.Catalog.BuiltInCatalog.Brands.Count + Domain.Catalog.BuiltInCatalog.Categories.Sum(c => 1 + c.Children.Length);

    public static int SeededUnitCount { get; } = Domain.Catalog.DefaultUnits.All.Count + Domain.Catalog.BuiltInCatalog.ExtraUnits.Count;

    /// <summary>
    /// Removes the built-in brands and categories (S8b) so a test can roll the schema back to a version from before
    /// they existed, as on a device that ran that version.
    /// </summary>
    public Task ClearBuiltInListsAsync() => WithDbAsync(async db =>
    {
        await db.Database.ExecuteSqlRawAsync("DELETE FROM categories WHERE depth = 3; DELETE FROM categories WHERE depth = 2; DELETE FROM categories; DELETE FROM brands; DELETE FROM app_settings WHERE key = 'catalog.builtin_lists_version';");
        return 0;
    });

    public async Task<T> WithDbAsync<T>(Func<LocalDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<LocalDbContext>());
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        SqliteConnection.ClearAllPools();
    }

    public static void DeleteDirectory(string directory)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort cleanup of temp files.
        }
    }
}

/// <summary>A server from before shared stock (404); the real one is used in the API's end-to-end tests.</summary>
internal sealed class NoStockApi : UniversalPOS.Application.Abstractions.Sync.ICloudStockApi
{
    private static UniversalPOS.Application.Devices.CloudRequestException NotFound => new(string.Empty, 404, "Not found.");

    public Task<UniversalPOS.Contracts.Sync.StockPullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default) => throw NotFound;

    public Task<UniversalPOS.Contracts.Sync.StockTotalsResponse> TotalsAsync(CancellationToken cancellationToken = default) => throw NotFound;

    public Task<UniversalPOS.Contracts.Sync.StoreTillsResponse> TillsAsync(CancellationToken cancellationToken = default) => throw NotFound;

    public Task<UniversalPOS.Contracts.Sync.ChangesResponse> WaitForChangesAsync(string? token, CancellationToken cancellationToken = default) => throw NotFound;
}

/// <summary>A server from before stock transfers (404); the real one is used in the API's end-to-end tests.</summary>
internal sealed class NoTransfersApi : UniversalPOS.Application.Abstractions.Sync.ICloudTransferApi
{
    public Task<UniversalPOS.Contracts.Sync.PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default) =>
        throw new UniversalPOS.Application.Devices.CloudRequestException(string.Empty, 404, "Not found.");

    public Task<UniversalPOS.Contracts.Sync.CancelTransferResponse> CancelAsync(Guid transferId, UniversalPOS.Contracts.Sync.CancelTransferRequest request,
        CancellationToken cancellationToken = default) =>
        throw new UniversalPOS.Application.Devices.CloudRequestException(string.Empty, 404, "Not found.");
}

/// <summary>A server from before Computers and gadgets (404); the real one is used in the API's end-to-end tests.</summary>
internal sealed class NoGadgetsApi : UniversalPOS.Application.Abstractions.Sync.ICloudGadgetApi
{
    public Task<UniversalPOS.Contracts.Sync.PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default) =>
        throw new UniversalPOS.Application.Devices.CloudRequestException(string.Empty, 404, "Not found.");

    public Task<UniversalPOS.Contracts.Sync.SerialLookupResponse> FindSerialAsync(string serial, CancellationToken cancellationToken = default) =>
        throw new UniversalPOS.Application.Devices.CloudRequestException(string.Empty, 404, "Not found.");
}
