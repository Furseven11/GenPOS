using Microsoft.EntityFrameworkCore;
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
public sealed partial class DeviceToCloudTests(ApiFactory factory) : IAsyncLifetime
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
        services.AddSingleton<IAppProblemLog>(new AppProblemFile(Path.Combine(dir, "problems.json"), "0.29.0+abc"));
        services.AddSingleton<IDeviceKeyStore, SoftwareDeviceKeyStore>();
        services.AddSingleton<UniversalPOS.Application.Abstractions.Hardware.ICounterHardwareSettings, CounterHardware>();
        services.AddSingleton<IDeviceCredentialVault, InMemoryDeviceCredentialVault>();
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.ICloudSyncApi>(sp =>
            new CloudSyncClient(factory.CreateDefaultClient(new OfflineSwitch(sp.GetRequiredService<OfflineSwitch.State>()), new DeviceAuthHandler(sp.GetRequiredService<DeviceTokenProvider>()))));
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.ICloudCounterApi>(sp =>
            new CloudCounterClient(factory.CreateDefaultClient(new DeviceAuthHandler(sp.GetRequiredService<DeviceTokenProvider>()))));
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.ICloudTransferApi>(sp =>
            new CloudTransferClient(factory.CreateDefaultClient(new DeviceAuthHandler(sp.GetRequiredService<DeviceTokenProvider>()))));
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.ICloudGadgetApi>(sp =>
            new CloudGadgetClient(factory.CreateDefaultClient(new DeviceAuthHandler(sp.GetRequiredService<DeviceTokenProvider>()))));
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.ICloudStockApi>(sp =>
            new CloudStockClient(factory.CreateDefaultClient(new OfflineSwitch(sp.GetRequiredService<OfflineSwitch.State>()),
                new DeviceAuthHandler(sp.GetRequiredService<DeviceTokenProvider>()))));
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.ILastPieceDecider>(sp =>
            new CloudStockClient(factory.CreateDefaultClient(new OfflineSwitch(sp.GetRequiredService<OfflineSwitch.State>()),
                new DeviceAuthHandler(sp.GetRequiredService<DeviceTokenProvider>()))));
        services.AddSingleton<UniversalPOS.Application.Abstractions.Sync.ICloudDeviceLogApi>(sp =>
            new CloudDeviceLogClient(factory.CreateDefaultClient(new DeviceAuthHandler(sp.GetRequiredService<DeviceTokenProvider>()))));
        services.AddSingleton<UniversalPOS.Application.Sync.ICloudPictureApi>(sp =>
            new CloudPictureClient(factory.CreateDefaultClient(new OfflineSwitch(sp.GetRequiredService<OfflineSwitch.State>()),
                new DeviceAuthHandler(sp.GetRequiredService<DeviceTokenProvider>()))));
        services.AddSingleton<OfflineSwitch.State>();
        services.AddUniversalPosSelfOrdering(new UniversalPOS.Infrastructure.SelfOrdering.SelfOrderServerOptions(0, Path.Combine(dir, "photos")));
        services.AddSingleton(sp => new CloudPhoneMenuClient(factory.CreateDefaultClient(new DeviceAuthHandler(sp.GetRequiredService<DeviceTokenProvider>()))));
        services.AddSingleton(sp => new CloudStoreOrderClient(factory.CreateDefaultClient(new DeviceAuthHandler(sp.GetRequiredService<DeviceTokenProvider>()))));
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
    public async Task Linked_device_uploads_its_whole_history_once_and_the_server_processes_it()
    {
        var device = await NewDeviceAsync();
        var code = $"UP-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var business = await In(device, sp => sp.GetRequiredService<CreateLocalBusinessHandler>().HandleAsync(new CreateLocalBusinessCommand(
            code, "Upload Trading", "Upload Mart", "MAIN", "Main Store", null, "Counter 1", DevicePlatform.Windows, "0.21.0",
            new FirstUserInput("owner", "Olivia", "135790", "owner-password-1"))));
        await In(device, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "135790"));
        var before = await In(device, sp => sp.GetRequiredService<UniversalPOS.Application.Sync.SyncStatusHandler>().GetAsync());
        before.IsLinked.ShouldBeFalse();
        before.Pending.ShouldBeGreaterThan(0); // the offline history waits in the outbox

        var linkCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand(linkCode, "owner-password-1")));

        var sync = device.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>();
        var run = await sync.SyncNowAsync();
        run.Error.ShouldBeNull();
        run.Pushed.ShouldBeGreaterThanOrEqualTo(before.Pending);
        (await sync.SyncNowAsync()).Pushed.ShouldBe(0); // nothing sent twice

        var after = await In(device, sp => sp.GetRequiredService<UniversalPOS.Application.Sync.SyncStatusHandler>().GetAsync());
        after.Pending.ShouldBe(0);
        after.LastSuccessAt.ShouldNotBeNull();
        after.ShowWarning.ShouldBeFalse();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Sync.SyncInboxProcessor>();
            while (await processor.RunOnceAsync() > 0)
            {
            }
        }

        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE source_device_id = @id AND tenant_id IS NOT NULL", business.DeviceId))
            .ShouldBe(run.Pushed);
        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE source_device_id = @id AND processing_status <> 'processed'", business.DeviceId))
            .ShouldBe(0);
        // The real device payloads land in the portal's tables (the built-in units are uploaded with the business).
        (await CountAsync("SELECT COUNT(*) FROM reporting.units WHERE tenant_id = @id", business.TenantId)).ShouldBeGreaterThan(0);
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
        await using (var scope = factory.SupportScope())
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

    private async Task<(ServiceProvider Device, string Code, CreateLocalBusinessResultIds Ids)> LinkedBusinessAsync(string prefix)
    {
        var device = await NewDeviceAsync();
        var code = $"{prefix}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var business = await In(device, sp => sp.GetRequiredService<CreateLocalBusinessHandler>().HandleAsync(new CreateLocalBusinessCommand(
            code, "Reconnect Trading", "Reconnect Mart", "MAIN", "Main Store", null, "Counter 1", DevicePlatform.Windows, "0.26.1",
            new FirstUserInput("owner", "Olivia", "135790", "owner-password-1"))));
        await In(device, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "135790"));
        var linkCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand(linkCode, "owner-password-1")));
        return (device, code, new CreateLocalBusinessResultIds(business.TenantId, business.BranchId, business.DeviceId));
    }

    private sealed record CreateLocalBusinessResultIds(Guid TenantId, Guid BranchId, Guid DeviceId);

    private static Task<CloudLinkStatus> StatusAsync(ServiceProvider device) =>
        In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().GetStatusAsync());

    private static Task ReconnectAsync(ServiceProvider device, string code) =>
        In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().ReconnectAsync(new ReconnectDeviceCommand(code, "owner-password-1")));

    private async Task BlockAsync(Guid deviceId)
    {
        await using var scope = factory.SupportScope();
        await scope.ServiceProvider.GetRequiredService<RevokeDeviceHandler>().HandleAsync(deviceId, "blocked in the portal");
    }

    [Fact]
    public async Task A_blocked_device_reconnects_with_a_code_for_its_store_and_uploads_what_waited()
    {
        var (device, code, ids) = await LinkedBusinessAsync("RB");
        await BlockAsync(ids.DeviceId);
        await Should.ThrowAsync<CloudRequestException>(() => In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync()));
        var refused = await StatusAsync(device);
        refused.NeedsReconnect.ShouldBeTrue();
        refused.SignInBroken.ShouldBeFalse();
        var sync = device.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>();
        (await sync.SyncNowAsync()).Error.ShouldNotBeNull();

        await ReconnectAsync(device, await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, code, "MAIN"));

        var status = await StatusAsync(device);
        status.IsLinked.ShouldBeTrue();
        status.RevokedAt.ShouldBeNull();
        status.NeedsReconnect.ShouldBeFalse();
        var run = await sync.SyncNowAsync();
        run.Error.ShouldBeNull();
        run.Pushed.ShouldBeGreaterThan(0);
        (await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync()))!.DeviceId.ShouldBe(ids.DeviceId); // same device
    }

    [Fact]
    public async Task A_device_with_a_broken_sign_in_reconnects_without_being_blocked_first()
    {
        var (device, code, ids) = await LinkedBusinessAsync("RS");
        var vault = device.GetRequiredService<IDeviceCredentialVault>();
        var old = (await vault.GetAsync())!;
        var link = await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync());
        link.ShouldNotBeNull();
        await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync());
        await vault.SaveAsync(old); // an old copy of the sign-in comes back
        (await Should.ThrowAsync<CloudRequestException>(() => In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync())))
            .ProblemType.ShouldBe(DeviceProblemTypes.TokenReuse);
        var refused = await StatusAsync(device);
        refused.SignInBroken.ShouldBeTrue();
        refused.NeedsReconnect.ShouldBeTrue();

        await ReconnectAsync(device, await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, code, "MAIN"));

        (await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync()))!.DeviceId.ShouldBe(ids.DeviceId);
    }

    [Fact]
    public async Task Reconnect_refuses_a_code_of_another_business()
    {
        var (device, code, ids) = await LinkedBusinessAsync("RX");
        var (_, otherCode, _) = await LinkedBusinessAsync("RY");
        await BlockAsync(ids.DeviceId);
        await Should.ThrowAsync<CloudRequestException>(() => In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync()));

        var wrong = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, otherCode, "MAIN");
        (await Should.ThrowAsync<CloudRequestException>(() => ReconnectAsync(device, wrong))).ProblemType.ShouldBe(DeviceProblemTypes.Conflict);

        (await StatusAsync(device)).NeedsReconnect.ShouldBeTrue();
        await ReconnectAsync(device, await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, code, "MAIN")); // the right one still works
    }

    [Fact]
    public async Task A_product_made_on_one_device_reaches_the_other_device_of_the_store()
    {
        var device1 = await NewDeviceAsync();
        var code = $"PL-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var business = await In(device1, sp => sp.GetRequiredService<CreateLocalBusinessHandler>().HandleAsync(new CreateLocalBusinessCommand(
            code, "Pull Trading", "Pull Mart", "MAIN", "Main Store", null, "Counter 1", DevicePlatform.Windows, "0.22.0",
            new FirstUserInput("owner", "Olivia", "135790", "owner-password-1"))));
        await In(device1, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "135790"));
        var linkCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        await In(device1, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand(linkCode, "owner-password-1")));
        var productId = await In(device1, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            var pc = await db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync();
            var vat = await db.TaxCategories.Where(t => t.Code == "VAT").Select(t => t.Id).SingleAsync();
            return await sp.GetRequiredService<UniversalPOS.Application.Catalog.ProductManagementHandler>().CreateAsync(
                new UniversalPOS.Application.Catalog.CreateProductCommand("300001", "Bear Brand 33g", null, UniversalPOS.Domain.Catalog.ProductType.NonStock,
                    pc, vat, null, null, false, "4800000000019", 14.50m));
        });
        var cashierId = await In(device1, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            var cashierRole = await db.Roles.Where(r => r.Code == "CASHIER").Select(r => r.Id).SingleAsync();
            return await sp.GetRequiredService<UserManagementHandler>().CreateAsync(new CreateUserCommand("maria", "Maria", "112233", null,
                [business.BranchId], [new RoleAssignmentInput(cashierRole, null)]));
        });
        (await device1.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>().SyncNowAsync()).Error.ShouldBeNull();
        await ProcessInboxAsync();

        // A second counter joins the store and downloads the catalog.
        var device2 = await NewDeviceAsync();
        var joinCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, code, "MAIN");
        await In(device2, sp => sp.GetRequiredService<DeviceCloudLinkHandler>()
            .JoinAccountAsync(new JoinAccountCommand(joinCode, "Counter 2", DevicePlatform.Android, "0.22.0")));
        await In(device2, sp => sp.GetRequiredService<FirstUserHandler>().CreateAsync(new FirstUserInput("owner2", "Olga", "246801", "owner-password-2")));
        var run = await device2.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>().SyncNowAsync();
        run.Error.ShouldBeNull();
        run.Pulled.ShouldBeGreaterThan(0);

        await In(device2, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            var product = await db.Products.AsNoTracking().Include(p => p.Barcodes).SingleAsync(p => p.Id == productId);
            product.Name.ShouldBe("Bear Brand 33g");
            product.Barcodes.Single().Code.ShouldBe("4800000000019");
            (await db.ProductPrices.AsNoTracking().Where(p => p.ProductId == productId).Select(p => p.Amount).ToListAsync())
                .ShouldContain(new UniversalPOS.Domain.Common.Money(14.50m));
        });

        // The cashier made on counter 1 is on counter 2 with counter 2's own Cashier role, without a PIN (set on the counter).
        await In(device2, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            var maria = await db.Users.AsNoTracking().SingleAsync(u => u.Id == cashierId);
            maria.PinHash.ShouldBeNull();
            var localCashier = await db.Roles.Where(r => r.Code == "CASHIER").Select(r => r.Id).SingleAsync();
            maria.RoleAssignments.Single().RoleId.ShouldBe(localCashier);
            maria.HasBranch(business.BranchId).ShouldBeTrue();
        });

        // Counter 2's own first user goes up and comes down on counter 1 with counter 1's Admin role; the server keeps one role per code.
        (await device2.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>().SyncNowAsync()).Error.ShouldBeNull();
        await ProcessInboxAsync();
        (await device1.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>().SyncNowAsync()).Error.ShouldBeNull();
        await In(device1, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            var olga = await db.Users.AsNoTracking().SingleAsync(u => u.Username == "owner2");
            var localAdmin = await db.Roles.Where(r => r.Code == "ADMIN").Select(r => r.Id).SingleAsync(); // a joined counter's first user is an Admin
            olga.RoleAssignments.Select(a => a.RoleId).ShouldContain(localAdmin);
            olga.PasswordHash.ShouldBeNull();
        });
        (await CountAsync("SELECT COUNT(*) FROM sync.master_records WHERE tenant_id = @id AND kind = 'role' AND payload->>'code' = 'ADMIN'",
            business.TenantId)).ShouldBe(1);
        (await CountAsync("SELECT COUNT(*) FROM sync.master_conflicts WHERE tenant_id = @id AND kind <> 'role'", business.TenantId)).ShouldBe(0);
    }

    [Fact]
    public async Task A_replacement_counter_continues_a_blocked_counters_numbers_and_grand_total_from_the_cloud()
    {
        var device1 = await NewDeviceAsync();
        var code = $"RC-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var business = await In(device1, sp => sp.GetRequiredService<CreateLocalBusinessHandler>().HandleAsync(new CreateLocalBusinessCommand(
            code, "Restore Trading", "Restore Mart", "MAIN", "Main Store", null, "Counter 1", DevicePlatform.Windows, "0.22.0",
            new FirstUserInput("owner", "Olivia", "135790", "owner-password-1"))));
        await In(device1, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "135790"));
        var linkCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        await In(device1, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand(linkCode, "owner-password-1")));
        var (productId, pc) = await In(device1, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            var unit = await db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync();
            var vat = await db.TaxCategories.Where(t => t.Code == "VAT").Select(t => t.Id).SingleAsync();
            var id = await sp.GetRequiredService<UniversalPOS.Application.Catalog.ProductManagementHandler>().CreateAsync(
                new UniversalPOS.Application.Catalog.CreateProductCommand("400001", "Rice 1kg", null, UniversalPOS.Domain.Catalog.ProductType.NonStock,
                    unit, vat, null, null, false, "4800000000019", 56m));
            return (id, unit);
        });

        async Task SellAsync(ServiceProvider device, string user, string pin)
        {
            await In(device, async sp =>
            {
                await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(user, pin);
                var shifts = sp.GetRequiredService<UniversalPOS.Application.Cash.ShiftHandler>();
                if ((await shifts.GetStatusAsync()).Open is null)
                {
                    await shifts.OpenAsync(new UniversalPOS.Application.Cash.OpenShiftCommand(1000m));
                }

                await sp.GetRequiredService<UniversalPOS.Application.Sales.CheckoutHandler>().CompleteAsync(new UniversalPOS.Application.Sales.CompleteSaleCommand(
                    new UniversalPOS.Application.Sales.CartInput(UniversalPOS.Domain.Sales.PriceMode.Auto,
                        [new UniversalPOS.Application.Sales.CartLineInput(productId, pc, 1)]), [new UniversalPOS.Application.Sales.TenderInput("CASH", 100)]));
            });
        }

        await SellAsync(device1, "owner", "135790");
        await SellAsync(device1, "owner", "135790");
        (await device1.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>().SyncNowAsync()).Error.ShouldBeNull();
        await ProcessInboxAsync();
        var device1Id = await In(device1, sp => sp.GetRequiredService<LocalDbContext>().Devices.Select(d => d.Id).SingleAsync());

        // A new counter joins; it can't continue counter 1 while counter 1 still works.
        var device2 = await NewDeviceAsync();
        var joinCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, code, "MAIN");
        await In(device2, sp => sp.GetRequiredService<DeviceCloudLinkHandler>()
            .JoinAccountAsync(new JoinAccountCommand(joinCode, "Counter 2", DevicePlatform.Android, "0.22.0")));
        await In(device2, sp => sp.GetRequiredService<FirstUserHandler>().CreateAsync(new FirstUserInput("owner2", "Olga", "246801", "owner-password-2")));
        (await device2.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>().SyncNowAsync()).Error.ShouldBeNull();
        Task<T> AsOlga<T>(Func<UniversalPOS.Application.Sync.ContinueOldCounterHandler, Task<T>> action) => In(device2, async sp =>
        {
            await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner2", "246801");
            return await action(sp.GetRequiredService<UniversalPOS.Application.Sync.ContinueOldCounterHandler>());
        });

        var listed = (await AsOlga(h => h.ListAsync())).Single();
        listed.LastSalesNumber.ShouldBe(2);
        listed.GrandTotal.ShouldBe(112m);
        listed.Blocked.ShouldBeFalse();
        (await Should.ThrowAsync<UniversalPOS.Application.Common.ValidationException>(() => AsOlga(h => h.ContinueAsync(device1Id))))
            .Message.ShouldContain("Block");

        // The owner blocks the broken counter 1; counter 2 continues it.
        await using (var scope = factory.SupportScope())
        {
            await scope.ServiceProvider.GetRequiredService<RevokeDeviceHandler>().HandleAsync(device1Id, "broken");
        }

        var done = await AsOlga(h => h.ContinueAsync(device1Id));
        done.LastSalesNumber.ShouldBe(2);
        await SellAsync(device2, "owner2", "246801");
        await In(device2, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            var me = await db.Devices.Where(d => d.Id != device1Id).Select(d => d.Id).SingleAsync();
            (await db.Sales.AsNoTracking().Where(x => x.DeviceId == me).Select(x => x.InvoiceNumber).SingleAsync()).ShouldBe("0000000003");
            (await db.TerminalTotalBalances.AsNoTracking().SingleAsync(b => b.DeviceId == me)).GrandTotal.Amount.ShouldBe(168m);
            (await db.EJournal.AsNoTracking().AnyAsync(j => j.DocumentType == "CONTINUE")).ShouldBeTrue();
        });

        // Counter 2 has sold now, so it can't continue anything again, and counter 1 is continued once.
        await Should.ThrowAsync<UniversalPOS.Application.Common.ValidationException>(() => AsOlga(h => h.ContinueAsync(device1Id)));
        (await CountAsync("SELECT COUNT(*) FROM sync.counter_continuations WHERE tenant_id = @id", business.TenantId)).ShouldBe(1);

        // Counter 1 can't come back: both would print the same receipt numbers.
        await Should.ThrowAsync<CloudRequestException>(() => In(device1, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync()));
        (await Should.ThrowAsync<CloudRequestException>(async () =>
            await ReconnectAsync(device1, await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, code, "MAIN"))))
            .Message.ShouldContain("receipt numbers");
    }

    /// <summary>A linked business with a cashier in the cloud, and a second device that joined with a device code.</summary>
    private async Task<(ServiceProvider Device1, ServiceProvider Device2, CreateLocalBusinessResultIds Ids)> JoinedSecondDeviceAsync(string prefix)
    {
        var (device1, code, ids) = await LinkedBusinessAsync(prefix);
        await In(device1, async sp =>
        {
            var cashier = await sp.GetRequiredService<LocalDbContext>().Roles.Where(r => r.Code == "CASHIER").Select(r => r.Id).SingleAsync();
            await sp.GetRequiredService<UserManagementHandler>().CreateAsync(new CreateUserCommand("maria", "Maria", "112233", null,
                [ids.BranchId], [new RoleAssignmentInput(cashier, null)]));
        });
        (await device1.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>().SyncNowAsync()).Error.ShouldBeNull();
        await ProcessInboxAsync();

        var device2 = await NewDeviceAsync();
        var joinCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, code, "MAIN");
        await In(device2, sp => sp.GetRequiredService<DeviceCloudLinkHandler>()
            .JoinAccountAsync(new JoinAccountCommand(joinCode, "Tablet", DevicePlatform.Android, "0.28.0")));
        return (device1, device2, ids);
    }

    private static Task<IReadOnlyList<JoinedOwner>> LoadOwnersAsync(ServiceProvider device) =>
        In(device, sp => sp.GetRequiredService<JoinedOwnerHandler>().LoadAsync());

    private static Task SetOwnerAsync(ServiceProvider device, Guid userId) => In(device, sp => sp.GetRequiredService<JoinedOwnerHandler>()
        .SetCredentialsAsync(new SetOwnerCredentialsCommand(userId, "246801", "tablet-password-1")));

    private static Task<StartupState> StateAsync(ServiceProvider device) =>
        In(device, sp => sp.GetRequiredService<FirstUserHandler>().GetStartupStateAsync());

    [Fact]
    public async Task The_owner_sets_up_a_joined_device_with_their_own_account_and_then_the_staff()
    {
        var (device1, device2, _) = await JoinedSecondDeviceAsync("OW");
        var ownerId = await In(device1, sp => sp.GetRequiredService<LocalDbContext>().Users.Where(u => u.Username == "owner").Select(u => u.Id).SingleAsync());

        // Name and username come from the cloud; the PIN and password are chosen on the device.
        var owner = (await LoadOwnersAsync(device2)).Single();
        owner.ShouldBe(new JoinedOwner(ownerId, "Olivia", "owner"));
        (await StateAsync(device2)).ShouldBe(StartupState.NeedsFirstUser);
        await Should.ThrowAsync<UniversalPOS.Application.Common.ValidationException>(() => // nobody else can take the first place
            In(device2, sp => sp.GetRequiredService<FirstUserHandler>().CreateAsync(new FirstUserInput("other", "Other", "246801", "other-password-1"))));
        var mariaId = await In(device2, sp => sp.GetRequiredService<LocalDbContext>().Users.Where(u => u.Username == "maria").Select(u => u.Id).SingleAsync());
        await Should.ThrowAsync<UniversalPOS.Application.Common.ValidationException>(() => SetOwnerAsync(device2, mariaId));

        await SetOwnerAsync(device2, ownerId);

        (await StateAsync(device2)).ShouldBe(StartupState.Ready);
        await Should.ThrowAsync<UniversalPOS.Application.Common.ValidationException>(() => SetOwnerAsync(device2, ownerId)); // once only
        (await In(device2, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "246801"))).IsOwner.ShouldBeTrue();

        // The owner gives Maria a PIN here; then she can switch in.
        var tiles = await In(device2, sp => sp.GetRequiredService<UserManagementHandler>().ListForSignInAsync());
        tiles.Single(t => t.Id == mariaId).HasPin.ShouldBeFalse();
        tiles.Single(t => t.Id == ownerId).HasPin.ShouldBeTrue();
        await In(device2, sp => sp.GetRequiredService<UserManagementHandler>().ResetPinAsync(new ResetUserPinCommand(mariaId, "445566")));
        (await In(device2, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("maria", "445566"))).IsOwner.ShouldBeFalse();

        // Nothing about the owner went back up, and the PIN on the first device is unchanged.
        (await device2.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>().SyncNowAsync()).Error.ShouldBeNull();
        await ProcessInboxAsync();
        (await device1.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>().SyncNowAsync()).Error.ShouldBeNull();
        (await In(device1, sp => sp.GetRequiredService<LocalDbContext>().Users.CountAsync())).ShouldBe(2);
        (await In(device1, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "135790"))).IsOwner.ShouldBeTrue();
    }

    [Fact]
    public async Task A_device_that_joined_with_an_older_app_and_downloaded_too_early_can_still_be_set_up()
    {
        // Before 0.28.0 the background download ran while the set-up screen was open: staff arrived without PINs and the built-in
        // roles were saved as custom ones, so nobody could sign in and the owner was not an Owner.
        var (_, device2, _) = await JoinedSecondDeviceAsync("EA");
        (await device2.GetRequiredService<UniversalPOS.Application.Abstractions.Sync.ISyncService>().SyncNowAsync()).Error.ShouldBeNull();
        await In(device2, sp => sp.GetRequiredService<LocalDbContext>().Roles.ExecuteUpdateAsync(s => s.SetProperty(r => r.IsSystem, false)));

        (await StateAsync(device2)).ShouldBe(StartupState.NeedsFirstUser);
        var owner = (await LoadOwnersAsync(device2)).Single();
        await SetOwnerAsync(device2, owner.UserId);

        (await In(device2, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "246801"))).IsOwner.ShouldBeTrue();
        (await In(device2, sp => sp.GetRequiredService<LocalDbContext>().Roles.CountAsync(r => r.IsSystem))).ShouldBe(4);
    }

    [Fact]
    public async Task Owner_details_that_cannot_be_downloaded_give_a_message_and_no_other_way_in()
    {
        var (_, device2, _) = await JoinedSecondDeviceAsync("OF");
        await BlockAsync((await device2.GetRequiredService<IDeviceCredentialVault>().GetAsync())!.DeviceId);

        (await Should.ThrowAsync<UniversalPOS.Application.Common.ValidationException>(() => LoadOwnersAsync(device2)))
            .Message.ShouldContain("could not be downloaded");
        (await StateAsync(device2)).ShouldBe(StartupState.NeedsFirstUser);
    }

    private async Task ProcessInboxAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Sync.SyncInboxProcessor>();
        while (await processor.RunOnceAsync() > 0)
        {
        }
    }
}
