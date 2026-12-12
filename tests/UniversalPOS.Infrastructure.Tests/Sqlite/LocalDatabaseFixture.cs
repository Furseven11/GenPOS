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
