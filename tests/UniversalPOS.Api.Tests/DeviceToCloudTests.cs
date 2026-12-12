using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using UniversalPOS.Application;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure;
using UniversalPOS.Infrastructure.Cloud;
using UniversalPOS.Infrastructure.Security;
using UniversalPOS.Infrastructure.Sqlite;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Security;

namespace UniversalPOS.Api.Tests;

/// <summary>
/// End to end: the device-side application (encrypted SQLite, real HTTP client, software key) linking to and
/// joining through the real Cloud API with PostgreSQL.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DeviceToCloudTests(ApiFactory factory) : IAsyncLifetime
{
    private readonly List<(ServiceProvider Services, string Directory)> _devices = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var (services, dir) in _devices)
        {
            await services.DisposeAsync();
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }

    private async Task<ServiceProvider> NewDeviceAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "upos-e2e", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddUniversalPosApplication();
        services.AddUniversalPosSecurity();
        services.AddUniversalPosSqlite(new SqliteDatabaseOptions { DatabasePath = Path.Combine(dir, "universalpos.db") });
        services.AddSingleton<ILocalKeyStore, InMemoryLocalKeyStore>();
        services.AddSingleton<ICloudDeviceApi>(new CloudDeviceClient(factory.CreateClient()));
        services.AddSingleton<IDeviceKeyStore, SoftwareDeviceKeyStore>();
        services.AddSingleton<IDeviceCredentialVault, InMemoryDeviceCredentialVault>();
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        _devices.Add((provider, dir));
        return provider;
    }

    private static async Task<T> In<T>(ServiceProvider device, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = device.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static Task In(ServiceProvider device, Func<IServiceProvider, Task> action) => In(device, async sp =>
    {
        await action(sp);
        return true;
    });

    private async Task<long> CountAsync(string sql, Guid id)
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Offline_business_links_joins_a_second_device_and_sees_revocation()
    {
        // Device 1 starts offline.
        var device1 = await NewDeviceAsync();
        var code = $"E2E-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var business = await In(device1, sp => sp.GetRequiredService<CreateLocalBusinessHandler>().HandleAsync(new CreateLocalBusinessCommand(
            code, "E2E Trading Inc.", "E2E Mart", "MAIN", "Main Store", null, "Counter 1", DevicePlatform.Windows, "0.2.0",
            new FirstUserInput("owner", "Olivia", "135790", "owner-password-1"))));
        await In(device1, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "135790"));

        // Owner links it with a link-business code.
        var linkCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        await In(device1, sp => sp.GetRequiredService<DeviceCloudLinkHandler>()
            .LinkBusinessAsync(new LinkBusinessCommand(linkCode.ToLowerInvariant(), "owner-password-1")));

        (await CountAsync("SELECT COUNT(*) FROM platform.tenants WHERE id = @id", business.TenantId)).ShouldBe(1);
        (await CountAsync("SELECT COUNT(*) FROM identity.device_credentials WHERE device_id = @id", business.DeviceId)).ShouldBe(1);
        var status = await In(device1, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync());
        status!.TenantId.ShouldBe(business.TenantId);
        (await In(device1, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().GetStatusAsync())).IsLinked.ShouldBeTrue();

        // Device 2 joins the same store with a join-branch code.
        var device2 = await NewDeviceAsync();
        var joinCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, code, "MAIN");
        await In(device2, sp => sp.GetRequiredService<DeviceCloudLinkHandler>()
            .JoinAccountAsync(new JoinAccountCommand(joinCode, "Counter 2", DevicePlatform.Android, "0.2.0")));
        var summary = await In(device2, sp => sp.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync());
        summary!.TenantId.ShouldBe(business.TenantId);
        summary.BranchId.ShouldBe(business.BranchId);
        (await In(device2, sp => sp.GetRequiredService<FirstUserHandler>().GetStartupStateAsync())).ShouldBe(StartupState.NeedsFirstUser);

        // The owner revokes device 1 on the server; the device learns it on its next token refresh.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<RevokeDeviceHandler>().HandleAsync(business.DeviceId, "lost");
        }

        var ex = await Should.ThrowAsync<CloudRequestException>(() =>
            In(device1, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync()));
        ex.ProblemType.ShouldBe(DeviceProblemTypes.DeviceRevoked);
        var after = await In(device1, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().GetStatusAsync());
        after.RevokedAt.ShouldNotBeNull();
        (await In(device1, sp => sp.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync())).ShouldNotBeNull(); // data kept
    }
}
