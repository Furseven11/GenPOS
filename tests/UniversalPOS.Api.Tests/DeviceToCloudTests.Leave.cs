using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Backup;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Portal;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>Transfer this device to another account, and reset it (docs/SPRINT-45.md): real device, real API, real PostgreSQL.</summary>
public sealed partial class DeviceToCloudTests
{
    private const string OwnerPassword = "owner-password-1";

    private static Task<LeaveDevicePlan> CheckLeaveAsync(ServiceProvider device, string? code, string password = OwnerPassword) =>
        In(device, sp => sp.GetRequiredService<LeaveDeviceHandler>().CheckAsync(new LeaveDeviceCommand(code, password)));

    private static async Task LeaveRefusedAsync(ServiceProvider device, string? code, string why) =>
        (await Should.ThrowAsync<Exception>(() => CheckLeaveAsync(device, code))).Message.ShouldContain(why);

    private static Task SaveBackupAsync(ServiceProvider device) =>
        In(device, sp => sp.GetRequiredService<BackupHandler>().ExportAsync(Stream.Null, "backup-pass-1", moveOut: false));

    private static Task CloseShiftAsync(ServiceProvider device) => In(device, async sp =>
    {
        var shifts = sp.GetRequiredService<ShiftHandler>();
        var expected = (await shifts.GetStatusAsync()).Open!.Expected;
        await shifts.CloseAsync(new CloseShiftCommand(new CountInput(null, expected), null), PaperWidth.Mm58);
    });

    /// <summary>What the app does: leave, sign out, open the database again. The old one must still be there, set aside.</summary>
    private async Task LeaveAndOpenAgainAsync(ServiceProvider device, string? code)
    {
        await In(device, sp => sp.GetRequiredService<LeaveDeviceHandler>().LeaveAsync(new LeaveDeviceCommand(code, OwnerPassword)));
        await In(device, sp => sp.GetRequiredService<SignInHandler>().SignOutAsync());
        await device.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        (await In(device, sp => sp.GetRequiredService<FirstUserHandler>().GetStartupStateAsync())).ShouldBe(StartupState.NotSetUp);
        Directory.GetFiles(_devices.Single(d => d.Services == device).Directory, "universalpos.db.moved-*.kept").ShouldNotBeEmpty();
    }

    private async Task<ServiceProvider> OfflineBusinessAsync()
    {
        var device = await NewDeviceAsync();
        await In(device, sp => sp.GetRequiredService<CreateLocalBusinessHandler>().HandleAsync(new CreateLocalBusinessCommand(
            $"OFF-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}", "Offline Trading", "Offline Mart", "MAIN", "Main Store", null, "Counter 1",
            DevicePlatform.Windows, "0.46.0", new FirstUserInput("owner", "Olivia", "135790", OwnerPassword))));
        await In(device, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "135790"));
        return device;
    }

    private Task<string> CounterCodeAsync(string business) => TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, business, "MAIN");

    private Task<PortalDevice> OnPortalAsync(Guid tenant, Guid device) =>
        PortalAsync(tenant, async (sp, actor) => (await sp.GetRequiredService<PortalDevicesHandler>().ListAsync(actor)).Single(d => d.Id == device));

    [Fact]
    public async Task A_device_set_up_offline_joins_an_existing_account_and_brings_nothing_of_its_own()
    {
        var (host, business, ids) = await LinkedBusinessAsync("TA");
        await SyncAllAsync(host);
        var b = await OfflineBusinessAsync();
        var (item, unit) = await NewStockItemAsync(b, "700100");
        await SellOneItemAsync(b, item, unit, 1m);
        var code = await CounterCodeAsync(business);

        (await Should.ThrowAsync<ValidationException>(() => CheckLeaveAsync(b, code, "guess-guess"))).Message.ShouldContain("password is wrong");
        await LeaveRefusedAsync(b, code, "Close the shift");
        await CloseShiftAsync(b);
        await LeaveRefusedAsync(b, "ABCD-EFGH-JKMN", "not valid");
        await LeaveRefusedAsync(b, await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness), "Link business code");
        await LeaveRefusedAsync(b, code, "Save a backup file first");
        await SaveBackupAsync(b);

        (await CheckLeaveAsync(b, code)).ShouldSatisfyAllConditions(
            p => p.FromBusiness.ShouldBe("Offline Mart"), p => p.ToBranch.ShouldBe("Main Store"), p => p.SameBusiness.ShouldBeFalse(),
            p => p.NotUploaded.ShouldBeGreaterThan(0), p => p.StillListed.ShouldBeFalse());

        await LeaveAndOpenAgainAsync(b, code);
        await JoinAsOwnerAsync(b, code);
        await SyncAllAsync(b);
        var now = await In(b, sp => sp.GetRequiredService<DeviceContextReader>().GetRequiredAsync(default));
        (now.TenantId, now.BranchId).ShouldBe((ids.TenantId, ids.BranchId));
        (await In(b, sp => sp.GetRequiredService<LocalDbContext>().Sales.CountAsync())).ShouldBe(0);
        (await CountAsync("SELECT COUNT(*) FROM reporting.products WHERE id = @id", item)).ShouldBe(0); // never reached the other client's account
    }

    [Fact]
    public async Task A_linked_device_goes_to_another_account_and_its_records_stay_with_the_old_one()
    {
        var (a, _, old) = await LinkedBusinessAsync("TB");
        var (item, unit) = await NewStockItemAsync(a, "700101");
        await SellOneItemAsync(a, item, unit, 2m);
        await CloseShiftAsync(a);
        await SaveBackupAsync(a);
        var (host, business, other) = await LinkedBusinessAsync("TC");
        await SyncAllAsync(host);
        var code = await CounterCodeAsync(business);

        var plan = await CheckLeaveAsync(a, code);
        (plan.SameBusiness, plan.NotUploaded, plan.StillListed).ShouldBe((false, 0, false)); // what waited was uploaded by the check
        (await OnPortalAsync(old.TenantId, old.DeviceId)).IsBlocked.ShouldBeFalse(); // and nothing else changed

        await LeaveAndOpenAgainAsync(a, code);
        await JoinAsOwnerAsync(a, code);
        await SyncAllAsync(a);
        var now = await In(a, sp => sp.GetRequiredService<DeviceContextReader>().GetRequiredAsync(default));
        now.TenantId.ShouldBe(other.TenantId);
        now.DeviceId.ShouldNotBe(old.DeviceId);

        // The old account keeps the records and is not told where the device went.
        (await OnPortalAsync(old.TenantId, old.DeviceId)).ShouldSatisfyAllConditions(d => d.IsMoved.ShouldBeTrue(), d => d.BlockedReason.ShouldBe("moved to another account"));
        (await CountAsync("SELECT COUNT(*) FROM reporting.sales WHERE tenant_id = @id", old.TenantId)).ShouldBe(1);
        (await CountAsync("SELECT COUNT(*) FROM reporting.sales WHERE tenant_id = @id", other.TenantId)).ShouldBe(0);
    }

    [Fact]
    public async Task A_reset_device_leaves_its_account_and_starts_as_new()
    {
        var (a, business, ids) = await LinkedBusinessAsync("RS");
        var (item, unit) = await NewStockItemAsync(a, "700102");
        await SellOneItemAsync(a, item, unit, 1m);
        await CloseShiftAsync(a);
        await LeaveRefusedAsync(a, null, "Save a backup file first");
        await SaveBackupAsync(a);
        Internet(a, false);
        await In(a, sp => sp.GetRequiredService<UniversalPOS.Application.Catalog.CatalogSetupHandler>().SaveCategoryAsync(new(null, "Late", null)));
        await LeaveRefusedAsync(a, null, "not uploaded yet");
        Internet(a, true);

        (await CheckLeaveAsync(a, null)).ToBusiness.ShouldBeNull();
        await LeaveAndOpenAgainAsync(a, null);
        await ProcessInboxAsync();
        (await OnPortalAsync(ids.TenantId, ids.DeviceId)).ShouldSatisfyAllConditions(d => d.IsReset.ShouldBeTrue(), d => d.IsMoved.ShouldBeFalse());

        await JoinAsOwnerAsync(a, await CounterCodeAsync(business)); // can come back, as a new counter
        (await In(a, sp => sp.GetRequiredService<DeviceContextReader>().GetRequiredAsync(default))).DeviceId.ShouldNotBe(ids.DeviceId);
    }

    [Fact]
    public async Task A_blocked_device_can_be_reset_and_says_what_was_never_uploaded()
    {
        var (a, _, ids) = await LinkedBusinessAsync("RK");
        await SyncAllAsync(a);
        await BlockAsync(ids.DeviceId);
        await NewStockItemAsync(a, "700103");
        await Should.ThrowAsync<CloudRequestException>(() => In(a, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync()));
        await LeaveRefusedAsync(a, null, "Save a backup file first");
        await SaveBackupAsync(a);
        var plan = await CheckLeaveAsync(a, null);
        plan.NotUploaded.ShouldBeGreaterThan(0);
        plan.StillListed.ShouldBeFalse(); // blocked there already
        await LeaveAndOpenAgainAsync(a, null);
    }

    [Fact]
    public async Task Only_an_owner_can_transfer_or_reset_also_when_a_role_may_link_the_business()
    {
        var (a, business, ids) = await LinkedBusinessAsync("RO");
        var code = await CounterCodeAsync(business);
        await In(a, async sp =>
        {
            var role = await sp.GetRequiredService<RoleManagementHandler>().CreateAsync(new CreateRoleCommand("LINKER", "Linker", [Permissions.BusinessLink]));
            await sp.GetRequiredService<UserManagementHandler>().CreateAsync(new CreateUserCommand("lino", "Lino", "864213", "lino-password-1",
                [ids.BranchId], [new RoleAssignmentInput(role, null)]));
            await sp.GetRequiredService<SignInHandler>().SignOutAsync();
            await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("lino", "864213");
        });
        foreach (var target in new[] { code, null })
        {
            (await Should.ThrowAsync<ForbiddenException>(() => CheckLeaveAsync(a, target, "lino-password-1"))).Message.ShouldContain("Only an owner");
        }
    }

    [Fact]
    public async Task A_BIR_registered_device_cannot_start_its_numbers_again()
    {
        var a = await OfflineBusinessAsync();
        await SaveBackupAsync(a);
        await In(a, sp => sp.GetRequiredService<BirRegistrationHandler>().SaveAsync(new SaveBirRegistrationCommand(new TerminalRegistrationDetails(
            "Offline Trading", "Lipa City", true, "123456789-00000", null, "Supplier", "Lipa City", "987654321-00000", "ACC-1", new DateOnly(2026, 1, 1),
            new DateOnly(2031, 1, 1), "PTU-1", new DateOnly(2026, 1, 1), "MIN-1", "SN-1", null))));
        await LeaveRefusedAsync(a, null, "registered with the BIR");
        var (_, business, _) = await LinkedBusinessAsync("RG");
        await LeaveRefusedAsync(a, await CounterCodeAsync(business), "registered with the BIR");
        await In(a, sp => sp.GetRequiredService<BirRegistrationHandler>().ClearAsync());
        (await CheckLeaveAsync(a, null)).ToBusiness.ShouldBeNull();
    }

    [Fact]
    public async Task A_full_plan_is_found_before_the_device_leaves_and_the_move_call_stays_inside_one_business()
    {
        var (a, _, _) = await LinkedBusinessAsync("FA");
        var full = await NewDeviceAsync();
        var business = $"FB-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        await In(full, sp => sp.GetRequiredService<CreateLocalBusinessHandler>().HandleAsync(new CreateLocalBusinessCommand(
            business, "Full Trading", null, "MAIN", "Main Store", null, "Counter 1", DevicePlatform.Windows, "0.46.0", new FirstUserInput("owner", "Olivia", "135790", OwnerPassword))));
        await In(full, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "135790"));
        var link = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        await In(full, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand(link, OwnerPassword)));
        var code = await CounterCodeAsync(business);
        (await CheckLeaveAsync(a, code)).ToBusiness.ShouldNotBeNull();

        var tenant = (await In(full, sp => sp.GetRequiredService<DeviceContextReader>().GetRequiredAsync(default))).TenantId;
        await using (var db = new Npgsql.NpgsqlConnection(factory.ConnectionString))
        {
            await db.OpenAsync();
            await using var cmd = new Npgsql.NpgsqlCommand("UPDATE platform.accounts SET status = 'Suspended' WHERE tenant_id = @id", db);
            cmd.Parameters.AddWithValue("id", tenant);
            (await cmd.ExecuteNonQueryAsync()).ShouldBe(1);
        }

        await LeaveRefusedAsync(a, code, "suspended");
        var token = await In(a, sp => sp.GetRequiredService<DeviceTokenProvider>().GetAccessTokenAsync());
        (await Should.ThrowAsync<CloudRequestException>(() => In(a, sp => sp.GetRequiredService<ICloudDeviceApi>().MoveAsync(token!, new MoveDeviceRequest(code, true)))))
            .Message.ShouldContain("not valid");
    }
}
