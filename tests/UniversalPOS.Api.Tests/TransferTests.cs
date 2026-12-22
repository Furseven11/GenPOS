using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>Sprint 13: stock transfers between two stores, each a real device database, through the real API and PostgreSQL.</summary>
public sealed partial class DeviceToCloudTests
{
    private sealed record TwoStores(ServiceProvider Main, ServiceProvider Second, Guid TenantId, Guid MainId, Guid SecondId, Guid Rice, Guid Sack, string Code);

    /// <summary>A main store with 100 KG of rice at 52.00 and a second store on its own device.</summary>
    private async Task<TwoStores> TwoStoresAsync()
    {
        var main = await NewDeviceAsync();
        var code = $"TR-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var business = await In(main, sp => sp.GetRequiredService<CreateLocalBusinessHandler>().HandleAsync(new CreateLocalBusinessCommand(
            code, "Transfer Trading", "Transfer Mart", "MAIN", "Main Store", null, "Counter 1", DevicePlatform.Windows, "0.25.0",
            new FirstUserInput("owner", "Olivia", "135790", "owner-password-1"))));
        await In(main, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync("owner", "135790"));
        var linkCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        await In(main, sp => sp.GetRequiredService<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand(linkCode, "owner-password-1")));
        var secondId = await In(main, sp => sp.GetRequiredService<BusinessAdministrationHandler>()
            .CreateBranchAsync(new CreateBranchCommand("B2", "Branch 2", null)));
        var (rice, sack) = await In(main, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            var kg = await db.Units.Where(u => u.Code == "KG").Select(u => u.Id).SingleAsync();
            var sackId = await db.Units.Where(u => u.Code == "SACK").Select(u => u.Id).SingleAsync();
            var vat = await db.TaxCategories.Where(t => t.Code == "VAT").Select(t => t.Id).SingleAsync();
            var products = sp.GetRequiredService<ProductManagementHandler>();
            var id = await products.CreateAsync(new CreateProductCommand("RICE", "Rice", null, ProductType.Stock, kg, vat, null, null, false, "4800000000019", 60m));
            await products.AddPackSizeAsync(new AddPackSizeCommand(id, sackId, 25m));
            var inventory = sp.GetRequiredService<InventoryHandler>();
            var doc = await inventory.CreateDraftAsync(new CreateStockDocumentCommand(StockDocumentType.Delivery));
            await inventory.SaveDraftAsync(new SaveStockDocumentCommand(doc, "NFA", null, null, null, [new StockLineInput(id, kg, 100m, 52m)]));
            await inventory.PostAsync(new PostStockDocumentCommand(doc));
            return (id, sackId);
        });
        await SyncAsync(main);
        var second = await JoinAsync(code, "B2", "ben");
        return new TwoStores(main, second, business.TenantId, business.BranchId, secondId, rice, sack, code);
    }

    private async Task<ServiceProvider> JoinAsync(string code, string branch, string user)
    {
        var device = await NewDeviceAsync();
        var joinCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, code, branch);
        await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>()
            .JoinAccountAsync(new JoinAccountCommand(joinCode, "Counter " + user, DevicePlatform.Android, "0.25.0")));
        await In(device, sp => sp.GetRequiredService<FirstUserHandler>().CreateAsync(new FirstUserInput(user, user, "246801", "owner-password-2")));
        await In(device, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(user, "246801"));
        await SyncAsync(device);
        return device;
    }

    /// <summary>Uploads and downloads, then lets the server file what came in.</summary>
    private async Task SyncAsync(ServiceProvider device)
    {
        (await device.GetRequiredService<ISyncService>().SyncNowAsync()).Error.ShouldBeNull();
        await ProcessInboxAsync();
    }

    private static Task<EditStockTransferResult> SendAsync(TwoStores s, decimal sacks) => In(s.Main, sp => sp.GetRequiredService<StockTransferHandler>()
        .SaveAsync(new EditStockTransferCommand(null, s.SecondId, null, [new TransferLineInput(s.Rice, s.Sack, sacks)], Send: true)));

    private static Task ReceiveAsync(ServiceProvider device, Guid id, decimal quantity, bool more = false) => In(device, sp =>
        sp.GetRequiredService<StockTransferHandler>().ReceiveAsync(new ReceiveStockTransferCommand(id, [new TransferQuantityInput(1, quantity)], more)));

    private static Task<StockTransferView> ViewAsync(ServiceProvider device, Guid id) =>
        In(device, sp => sp.GetRequiredService<StockTransferQueries>().GetAsync(id));

    private static Task<decimal> OnHandAsync(ServiceProvider device, Guid product) => In(device, async sp =>
        (await sp.GetRequiredService<LocalDbContext>().StockBalances.AsNoTracking().SingleOrDefaultAsync(b => b.ProductId == product))?.OnHand.Value ?? 0m);

    [Fact]
    public async Task A_transfer_travels_to_the_other_store_and_its_difference_comes_back()
    {
        var s = await TwoStoresAsync();
        var draft = await In(s.Main, sp => sp.GetRequiredService<StockTransferHandler>()
            .SaveAsync(new EditStockTransferCommand(null, s.SecondId, "first", [new TransferLineInput(s.Rice, s.Sack, 1m)], Send: false)));
        var sent = await In(s.Main, sp => sp.GetRequiredService<StockTransferHandler>()
            .SaveAsync(new EditStockTransferCommand(draft.TransferId, s.SecondId, null, [new TransferLineInput(s.Rice, s.Sack, 2m)], Send: true)));
        await SyncAsync(s.Main);
        (await OnHandAsync(s.Main, s.Rice)).ShouldBe(50m);

        await SyncAsync(s.Second);
        (await In(s.Second, sp => sp.GetRequiredService<StockTransferQueries>().ToReceiveAsync())).ShouldBe(1);
        var arriving = await ViewAsync(s.Second, sent.TransferId);
        (arriving.Number, arriving.FromStore, arriving.Lines.Single().Sent).ShouldBe((sent.Number, "Main Store", 50m));

        await ReceiveAsync(s.Second, sent.TransferId, 25m, more: true);
        await ReceiveAsync(s.Second, sent.TransferId, 15m);
        await SyncAsync(s.Second);
        (await OnHandAsync(s.Second, s.Rice)).ShouldBe(40m);

        await SyncAsync(s.Main);
        var back = await ViewAsync(s.Main, sent.TransferId);
        (back.Status, back.Lines.Single().Open, back.CanSettle, back.CanPutBack).ShouldBe((StockTransferStatus.Difference, 10m, true, true));
        await In(s.Main, sp => sp.GetRequiredService<StockTransferHandler>()
            .SettleAsync(new SettleStockTransferCommand(sent.TransferId, [new TransferQuantityInput(1, 10m)], PutBack: true)));
        await SyncAsync(s.Main);
        await SyncAsync(s.Second);
        (await ViewAsync(s.Second, sent.TransferId)).Status.ShouldBe(StockTransferStatus.Completed);
        (await OnHandAsync(s.Main, s.Rice)).ShouldBe(60m);

        // The server adds up both stores' movements, sets nothing aside, and a third store sees none of it.
        (await CountAsync("SELECT COALESCE(SUM(quantity_delta), 0)::bigint FROM reporting.stock_movements WHERE tenant_id = @id", s.TenantId)).ShouldBe(100);
        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE tenant_id = @id AND processing_status <> 'processed'", s.TenantId)).ShouldBe(0);
        (await CountAsync("SELECT COUNT(*) FROM sync.transfer_events WHERE tenant_id = @id", s.TenantId)).ShouldBe(4);
        await In(s.Main, sp => sp.GetRequiredService<BusinessAdministrationHandler>().CreateBranchAsync(new CreateBranchCommand("B3", "Branch 3", null)));
        await SyncAsync(s.Main);
        var third = await JoinAsync(s.Code, "B3", "cora");
        (await In(third, sp => sp.GetRequiredService<LocalDbContext>().StockTransfers.CountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task The_server_decides_between_cancelling_and_receiving()
    {
        var s = await TwoStoresAsync();
        var received = await SendAsync(s, 1m);
        var cancelled = await SendAsync(s, 1m);
        var neverUploaded = await SendAsync(s, 1m);
        await SyncAsync(s.Main);
        await SyncAsync(s.Second);

        // Received first, still waiting in the inbox: the cancel is refused.
        await ReceiveAsync(s.Second, received.TransferId, 25m);
        (await s.Second.GetRequiredService<ISyncService>().SyncNowAsync()).Error.ShouldBeNull();
        Task Cancel(Guid id) => In(s.Main, sp => sp.GetRequiredService<StockTransferHandler>().CancelAsync(new CancelStockTransferCommand(id)));
        (await Should.ThrowAsync<ValidationException>(() => Cancel(received.TransferId))).Message.ShouldContain("already received");
        await ProcessInboxAsync();
        (await Should.ThrowAsync<ValidationException>(() => Cancel(received.TransferId))).Message.ShouldContain("already received");

        // Cancelled first: the goods are back, and the other store can't receive it after its next sync.
        await Cancel(cancelled.TransferId);
        await Cancel(neverUploaded.TransferId);
        (await OnHandAsync(s.Main, s.Rice)).ShouldBe(75m);
        await SyncAsync(s.Main);

        // Another device of the second store had not synced yet and receives it anyway: flagged, then taken back.
        await ReceiveAsync(s.Second, cancelled.TransferId, 25m);
        await SyncAsync(s.Second);
        await SyncAsync(s.Second);
        var flagged = await ViewAsync(s.Second, cancelled.TransferId);
        flagged.Problem.ShouldBe(StockTransferProblem.ReceivedAfterCancel);
        await In(s.Second, sp => sp.GetRequiredService<StockTransferHandler>()
            .ReverseReceiptAsync(new ReverseTransferReceiptCommand(cancelled.TransferId, flagged.Entries.Single(e => e.CanReverse).Id)));
        await SyncAsync(s.Second);
        await SyncAsync(s.Main);
        var last = await ViewAsync(s.Main, cancelled.TransferId);
        (last.Status, last.Problem).ShouldBe((StockTransferStatus.Cancelled, StockTransferProblem.None));
        (await OnHandAsync(s.Second, s.Rice)).ShouldBe(25m);
        (await CountAsync("SELECT COALESCE(SUM(quantity_delta), 0)::bigint FROM reporting.stock_movements WHERE tenant_id = @id", s.TenantId)).ShouldBe(100);
        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE tenant_id = @id AND processing_status <> 'processed'", s.TenantId)).ShouldBe(0);
    }

    [Fact]
    public async Task A_transfer_can_be_cancelled_before_it_was_uploaded()
    {
        var s = await TwoStoresAsync();
        var sent = await SendAsync(s, 1m);
        await In(s.Main, sp => sp.GetRequiredService<StockTransferHandler>().CancelAsync(new CancelStockTransferCommand(sent.TransferId)));
        await SyncAsync(s.Main);
        await SyncAsync(s.Second);
        (await ViewAsync(s.Second, sent.TransferId)).Status.ShouldBe(StockTransferStatus.Cancelled);
        (await OnHandAsync(s.Main, s.Rice)).ShouldBe(100m);
    }
}
