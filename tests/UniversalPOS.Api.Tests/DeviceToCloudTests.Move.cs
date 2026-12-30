using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Backup;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>A device goes to another branch of the business (docs/SPRINT-30.md): real device, real API, real PostgreSQL.</summary>
public sealed partial class DeviceToCloudTests
{
    [Fact]
    public async Task A_device_moves_to_another_branch_as_a_new_counter_and_leaves_its_records_behind()
    {
        var (a, code, ids) = await LinkedBusinessAsync("MV");
        var (item, unit) = await NewStockItemAsync(a, "700001");
        await SyncAllAsync(a);
        var town = Guid.CreateVersion7();
        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            await sp.GetRequiredService<PortalBranchHandler>().AddAsync(actor, town, "B2", "Town branch", null, new HashSet<string> { "store" });
            await sp.GetRequiredService<PortalStockHandler>().ReceiveAsync(actor, new PortalDelivery(Guid.CreateVersion7(), town, null, null, null, [new PortalReceiveLine("700001", 4m, 6m)]));
            return true;
        });
        await SyncAllAsync(a);
        var b = await NewDeviceAsync();
        await JoinAsOwnerAsync(b, await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, code, "MAIN"));
        await SyncAllAsync(b);
        await StockAsync(b, StockDocumentType.Delivery, item, unit, 10m, 5m);
        await SellOneItemAsync(b, item, unit, 3m);
        var old = await In(b, sp => sp.GetRequiredService<DeviceContextReader>().GetRequiredAsync(default));

        var moveCode = (await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalDevicesHandler>().CreateMoveCodeAsync(actor, old.DeviceId, town))).Code;
        var command = new MoveToBranchCommand(moveCode, "tablet-password-1");
        Task<MoveToBranchPlan> CheckAsync(MoveToBranchCommand c) => In(b, sp => sp.GetRequiredService<MoveToBranchHandler>().CheckAsync(c));
        async Task RefusedAsync(string why, MoveToBranchCommand? c = null) => (await Should.ThrowAsync<Exception>(() => CheckAsync(c ?? command))).Message.ShouldContain(why);

        // Nothing that is only on the device may be left behind.
        await RefusedAsync("password is wrong", command with { OwnerPassword = "guess-guess" });
        await RefusedAsync("Close the shift");
        await In(b, async sp =>
        {
            var shifts = sp.GetRequiredService<ShiftHandler>();
            var expected = (await shifts.GetStatusAsync()).Open!.Expected;
            await shifts.CloseAsync(new CloseShiftCommand(new CountInput(null, expected), null), PaperWidth.Mm58);
        });
        await RefusedAsync("not valid", command with { ActivationCode = "ABCD-EFGH-JKMN" });
        await RefusedAsync("already in", command with { ActivationCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, code, "MAIN") });
        await RefusedAsync("Save a backup file first");
        await In(b, sp => sp.GetRequiredService<BackupHandler>().ExportAsync(Stream.Null, "backup-pass-1", moveOut: false));
        Internet(b, false);
        await RefusedAsync("not uploaded yet");
        Internet(b, true);

        // Checking changes nothing.
        (await CheckAsync(command)).ShouldSatisfyAllConditions(p => p.FromBranch.ShouldBe("Main Store"), p => p.ToBranch.ShouldBe("Town branch"), p => p.Refused.ShouldBe(0));
        (await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalDevicesHandler>().ListAsync(actor))).ShouldAllBe(d => !d.IsBlocked);

        await In(b, sp => sp.GetRequiredService<MoveToBranchHandler>().LeaveAsync(command));
        await In(b, sp => sp.GetRequiredService<SignInHandler>().SignOutAsync());
        await b.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        (await In(b, sp => sp.GetRequiredService<FirstUserHandler>().GetStartupStateAsync())).ShouldBe(StartupState.NotSetUp);
        var directory = _devices.Single(d => d.Services == b).Directory;
        new FileInfo(Directory.GetFiles(directory, "universalpos.db.moved-*.kept").ShouldHaveSingleItem()).Length.ShouldBeGreaterThan(0);

        await JoinAsOwnerAsync(b, moveCode);
        await SyncAllAsync(b, a);
        var now = await In(b, sp => sp.GetRequiredService<DeviceContextReader>().GetRequiredAsync(default));
        now.BranchId.ShouldBe(town);
        now.DeviceId.ShouldNotBe(old.DeviceId);
        (await In(b, sp => sp.GetRequiredService<LocalDbContext>().Sales.CountAsync())).ShouldBe(0);

        // Each branch keeps its own stock, also after a sale in the new branch.
        (await StockOfAsync(b))[item].OnHand.ShouldBe(4m);
        await SellOneItemAsync(b, item, unit, 1m);
        await SyncAllAsync(b, a);
        (await StockOfAsync(b))[item].OnHand.ShouldBe(3m);
        (await StockOfAsync(a))[item].OnHand.ShouldBe(7m);

        var devices = await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalDevicesHandler>().ListAsync(actor));
        devices.Single(d => d.Id == old.DeviceId).ShouldSatisfyAllConditions(d => d.IsMoved.ShouldBeTrue(), d => d.BlockedReason.ShouldBe("moved to Town branch"), d => d.StoreId.ShouldBe(ids.BranchId));
        devices.Single(d => d.Id == now.DeviceId).ShouldSatisfyAllConditions(d => d.IsBlocked.ShouldBeFalse(), d => d.StoreId.ShouldBe(town));
    }

    private static async Task JoinAsOwnerAsync(ServiceProvider device, string code)
    {
        await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().JoinAccountAsync(new JoinAccountCommand(code, "Till ben", DevicePlatform.Android, "0.37.0")));
        await SetOwnerAsync(device, (await LoadOwnersAsync(device)).Single().UserId);
        await In(device, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "246801"));
    }

    [Fact]
    public async Task Another_business_cannot_use_a_move_code()
    {
        var (a, _, _) = await LinkedBusinessAsync("MX");
        var (_, otherCode, _) = await LinkedBusinessAsync("MY");
        var foreign = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, otherCode, "MAIN");
        (await Should.ThrowAsync<CloudRequestException>(() => In(a, sp => sp.GetRequiredService<MoveToBranchHandler>()
            .CheckAsync(new MoveToBranchCommand(foreign, "owner-password-1"))))).Message.ShouldContain("not valid");
    }
}
