using System.Text.Json;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sales;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Tests;

/// <summary>Stock transfers between stores (docs/SPRINT-13.md), seen from one device: the other store's part arrives as sync changes.</summary>
public sealed class StockTransferTests : IDisposable
{
    private readonly TestApp _app = new();
    private Guid _here;
    private Guid _there;
    private Guid _rice;

    private FakeStore Store => _app.Store;
    private StockTransferHandler Transfers => _app.Get<StockTransferHandler>();
    private StockTransferQueries Queries => _app.Get<StockTransferQueries>();

    public void Dispose() => _app.Dispose();

    private Guid Unit(string code) => Store.Units.Single(u => u.Code == code).Id;

    private StockBalance Rice => Store.Balances.Single(b => b.ProductId == _rice && b.BranchId == _here);

    /// <summary>Main store with 100 KG of rice at 52.00, a second store, a linked device, a manager and a cashier.</summary>
    private async Task SetUpAsync(bool secondStore = true)
    {
        _here = (await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand())).BranchId;
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", "135790");
        if (secondStore)
        {
            _there = await _app.Get<BusinessAdministrationHandler>().CreateBranchAsync(new CreateBranchCommand("B2", "Branch 2", null));
        }

        var users = _app.Get<UserManagementHandler>();
        await users.CreateAsync(new CreateUserCommand("mara", "Mara Manager", "246801", null, [_here],
            [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Manager).Id, _here)]));
        await users.CreateAsync(new CreateUserCommand("carl", "Carl Cashier", "975310", null, [_here],
            [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));

        var products = _app.Get<ProductManagementHandler>();
        _rice = await products.CreateAsync(new CreateProductCommand("RICE", "Rice", null, ProductType.Stock, Unit("KG"),
            Store.TaxCategories.Single(t => t.Code == "VAT").Id, null, null, false));
        await products.AddPackSizeAsync(new AddPackSizeCommand(_rice, Unit("SACK"), 25m));
        var inventory = _app.Get<InventoryHandler>();
        var id = await inventory.CreateDraftAsync(new CreateStockDocumentCommand(StockDocumentType.Delivery));
        await inventory.SaveDraftAsync(new SaveStockDocumentCommand(id, "NFA", null, null, null, [new StockLineInput(_rice, Unit("KG"), 100m, 52m)]));
        await inventory.PostAsync(new PostStockDocumentCommand(id));
        _app.Cloud.Stored = new StoredDeviceCredential(Guid.CreateVersion7(), "token", DateTimeOffset.MaxValue);
    }

    private EditStockTransferCommand Two_sacks(bool send = true, decimal sacks = 2m) =>
        new(null, _there, "Plate ABC 123", [new TransferLineInput(_rice, Unit("SACK"), sacks)], send);

    private Task ApplyAsync(string kind, object payload) => _app.Get<StockTransferApplier>().ApplyInUnitAsync(Store, kind, payload);

    private TransferEntryPayload FromOther(Guid transferId, StockTransferEntryType type, decimal quantity, bool more = false) =>
        new(Guid.CreateVersion7(), transferId, Store.Transfers[0].TenantId, _there, Guid.CreateVersion7(), type.ToString(), more, null, null, _app.Clock.UtcNow,
            Guid.CreateVersion7(), "Ben", null, quantity == 0 ? [] : [new TransferEntryLinePayload(1, quantity)]);

    /// <summary>A transfer of 50 KG at 60.00 that the other store sent here.</summary>
    private async Task<Guid> IncomingAsync()
    {
        var tenant = Store.Branches.Single(b => b.Id == _here).TenantId;
        var sent = new TransferSentPayload(Guid.CreateVersion7(), tenant, _there, Guid.CreateVersion7(), _here, "Branch 2", "Main", "TRF-OTHER-000001", null,
            _app.Clock.UtcNow, Guid.CreateVersion7(), "Ben", null, [new TransferLinePayload(1, _rice, "RICE", "Rice", Unit("SACK"), "SACK", 25m, "KG", 50m, 60m)]);
        await ApplyAsync(StockTransferApplier.SentKind, sent);
        return sent.Id;
    }

    [Fact]
    public async Task Sending_takes_the_goods_out_at_average_cost_with_one_event()
    {
        await SetUpAsync();
        var before = Store.Outbox.Count;
        var sent = await Transfers.SaveAsync(Two_sacks());

        sent.Number!.ShouldStartWith("TRF-");
        (Rice.OnHand.Value, Rice.AverageCost.Amount).ShouldBe((50m, 52m));
        var move = Store.Movements.Single(m => m.Type == StockMovementType.TransferOut);
        (move.QuantityDelta.Value, move.UnitCost.Amount, move.DocumentId).ShouldBe((-50m, 52m, sent.TransferId));
        Store.Outbox.Skip(before).Select(o => o.EventType).ShouldBe([StockTransferEvents.Sent]);
        Store.Audit.Last().Action.ShouldBe("stock.transfer_sent");

        var list = await Queries.ListAsync(openOnly: true);
        list.Rows.Single().Status.ShouldBe(StockTransferStatus.OnTheWay);
        list.ValueOnTheWay.ShouldBe(2600m);
        (await _app.Get<InventoryQueries>().GetProductStockAsync(_rice)).Movements.First(m => m.Type == StockMovementType.TransferOut)
            .DocumentNumber.ShouldBe(sent.Number);
    }

    [Fact]
    public async Task More_than_on_hand_is_refused_and_a_draft_changes_nothing()
    {
        await SetUpAsync();
        (await Should.ThrowAsync<ValidationException>(() => Transfers.SaveAsync(Two_sacks(sacks: 5m)))).Message.ShouldContain("Rice");
        Rice.OnHand.Value.ShouldBe(100m);
        Store.Transfers.ShouldBeEmpty();

        var draft = await Transfers.SaveAsync(Two_sacks(send: false));
        draft.Number.ShouldBeNull();
        Rice.OnHand.Value.ShouldBe(100m);
        (await Transfers.SaveAsync(Two_sacks(sacks: 1m) with { TransferId = draft.TransferId })).Number.ShouldNotBeNull();
        Rice.OnHand.Value.ShouldBe(75m);
        await Should.ThrowAsync<ValidationException>(() => Transfers.DeleteDraftAsync(new DeleteTransferDraftCommand(draft.TransferId)));
    }

    [Fact]
    public async Task An_unlinked_device_can_not_send_and_a_single_store_has_nowhere_to_send()
    {
        await SetUpAsync();
        _app.Cloud.Stored = null;
        (await Should.ThrowAsync<ValidationException>(() => Transfers.SaveAsync(Two_sacks()))).Message.ShouldContain("Link this device");
        (await Queries.OtherStoresAsync()).Select(s => s.Name).ShouldBe(["Branch 2"]);

        using var single = new TestApp();
        await single.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await single.Get<SignInHandler>().SignInWithPinAsync("owner", "135790");
        (await single.Get<StockTransferQueries>().OtherStoresAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_cashier_sends_with_a_managers_pin_and_never_sees_costs()
    {
        await SetUpAsync();
        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", "975310");
        await Should.ThrowAsync<ApprovalRequiredException>(() => Transfers.SaveAsync(Two_sacks()));

        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.InventoryTransfer, "mara", "246801");
        var sent = await Transfers.SaveAsync(Two_sacks() with { ApprovalId = grant.Id });
        Store.Transfers.Single().ApprovedBy.ShouldNotBeNull();

        var view = await Queries.GetAsync(sent.TransferId);
        view.Value.ShouldBeNull();
        view.Lines.Single().UnitCost.ShouldBeNull();
        (await Queries.ListAsync(true)).ValueOnTheWay.ShouldBeNull();
    }

    [Fact]
    public async Task The_slip_lists_quantities_without_costs()
    {
        await SetUpAsync();
        var sent = await Transfers.SaveAsync(Two_sacks());
        var text = string.Join('\n', ReceiptBuilder.ToText(await Queries.SlipAsync(sent.TransferId, PaperWidth.Mm58)));
        text.ShouldContain("STOCK TRANSFER");
        text.ShouldContain("NOT A SALE");
        text.ShouldContain(sent.Number!);
        text.ShouldContain("Branch 2");
        text.ShouldContain("2 SACK (50 KG)");
        text.ShouldNotContain("52.00");
        text.ShouldNotContain("2,600");
    }

    [Fact]
    public async Task Receiving_adds_stock_at_the_senders_cost_and_re_averages()
    {
        await SetUpAsync();
        var id = await IncomingAsync();
        (await Queries.ToReceiveAsync()).ShouldBe(1);
        Rice.OnHand.Value.ShouldBe(100m); // on the way is in nobody's stock

        await Transfers.ReceiveAsync(new ReceiveStockTransferCommand(id, [new TransferQuantityInput(1, 25m)], MoreComing: true));
        (await Queries.ToReceiveAsync()).ShouldBe(1);
        await Should.ThrowAsync<ValidationException>(() =>
            Transfers.ReceiveAsync(new ReceiveStockTransferCommand(id, [new TransferQuantityInput(1, 26m)], false)));
        await Transfers.ReceiveAsync(new ReceiveStockTransferCommand(id, [new TransferQuantityInput(1, 25m)], MoreComing: false));

        Rice.OnHand.Value.ShouldBe(150m);
        Rice.Value.Amount.ShouldBe(5200m + 3000m, 0.05m);
        Store.Transfers.Single().Status.ShouldBe(StockTransferStatus.Completed);
        (await Queries.ToReceiveAsync()).ShouldBe(0);
        Store.Outbox.Count(o => o.EventType == StockTransferEvents.Entry).ShouldBe(2);
    }

    [Fact]
    public async Task Nothing_arrived_closes_the_count_as_a_difference()
    {
        await SetUpAsync();
        var id = await IncomingAsync();
        await Transfers.ReceiveAsync(new ReceiveStockTransferCommand(id, [], MoreComing: false));
        Store.Transfers.Single().Status.ShouldBe(StockTransferStatus.Difference);
        Rice.OnHand.Value.ShouldBe(100m);
        await Should.ThrowAsync<ValidationException>(() =>
            Transfers.SettleAsync(new SettleStockTransferCommand(id, [new TransferQuantityInput(1, 50m)], PutBack: true))); // only the sender settles
    }

    [Fact]
    public async Task The_sender_puts_back_or_loses_what_is_missing()
    {
        await SetUpAsync();
        var sent = await Transfers.SaveAsync(Two_sacks());
        await Should.ThrowAsync<ValidationException>(() =>
            Transfers.SettleAsync(new SettleStockTransferCommand(sent.TransferId, [new TransferQuantityInput(1, 10m)], PutBack: true)));
        await ApplyAsync(StockTransferApplier.EntryKind, FromOther(sent.TransferId, StockTransferEntryType.Receipt, 35m));
        (await Queries.ListAsync(true)).ToSettle.ShouldBe(1);

        await Transfers.SettleAsync(new SettleStockTransferCommand(sent.TransferId, [new TransferQuantityInput(1, 10m)], PutBack: true));
        await Transfers.SettleAsync(new SettleStockTransferCommand(sent.TransferId, [new TransferQuantityInput(1, 5m)], PutBack: false, "Torn sack"));

        Rice.OnHand.Value.ShouldBe(60m);
        var t = Store.Transfers.Single();
        (t.Status, t.ValueLost.Amount).ShouldBe((StockTransferStatus.Completed, 260m));
        (await Queries.ListAsync(false)).LostThisYear.ShouldBe(260m);
        (await Queries.ListAsync(true)).Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task Cancelling_puts_everything_back_unless_the_server_says_it_was_received()
    {
        await SetUpAsync();
        var first = await Transfers.SaveAsync(Two_sacks());
        _app.Transfers.FailWith = new CloudRequestException(string.Empty, 409, "The other store already received this transfer.");
        (await Should.ThrowAsync<ValidationException>(() => Transfers.CancelAsync(new CancelStockTransferCommand(first.TransferId))))
            .Message.ShouldContain("already received");
        Rice.OnHand.Value.ShouldBe(50m);

        // No internet: refused once an upload was tried, fine while it never left this device.
        _app.Transfers.FailWith = new CloudRequestException(string.Empty, 0, "No internet.");
        Store.UploadTried = true;
        (await Should.ThrowAsync<ValidationException>(() => Transfers.CancelAsync(new CancelStockTransferCommand(first.TransferId))))
            .Message.ShouldContain("needs internet");
        Store.UploadTried = false;
        await Transfers.CancelAsync(new CancelStockTransferCommand(first.TransferId));
        (Rice.OnHand.Value, Rice.AverageCost.Amount).ShouldBe((100m, 52m));

        // The server answers with an earlier cancellation (the app closed in between): the same entry is used.
        var second = await Transfers.SaveAsync(Two_sacks());
        _app.Transfers.FailWith = null;
        _app.Transfers.EarlierEntry = Guid.CreateVersion7();
        await Transfers.CancelAsync(new CancelStockTransferCommand(second.TransferId));
        Store.Transfers.Single(t => t.Id == second.TransferId).Entries.Single().Id.ShouldBe(_app.Transfers.EarlierEntry.Value);
        Rice.OnHand.Value.ShouldBe(100m);
    }

    [Fact]
    public async Task A_double_receipt_is_flagged_and_one_is_taken_back()
    {
        await SetUpAsync();
        var id = await IncomingAsync();
        await Transfers.ReceiveAsync(new ReceiveStockTransferCommand(id, [new TransferQuantityInput(1, 50m)], false));
        await ApplyAsync(StockTransferApplier.EntryKind, FromOther(id, StockTransferEntryType.Receipt, 50m) with { BranchId = _here });
        var view = await Queries.GetAsync(id);
        view.Problem.ShouldBe(StockTransferProblem.ReceivedTwice);
        var mine = view.Entries.Single(e => e.CanReverse);

        await Transfers.ReverseReceiptAsync(new ReverseTransferReceiptCommand(id, mine.Id));
        Rice.OnHand.Value.ShouldBe(100m);
        Store.Transfers.Single().Problem.ShouldBe(StockTransferProblem.None);
    }

    [Fact]
    public async Task The_servers_cancellation_waits_for_this_device_to_put_the_goods_back()
    {
        await SetUpAsync();
        var sent = await Transfers.SaveAsync(Two_sacks());
        var cancelled = FromOther(sent.TransferId, StockTransferEntryType.Cancellation, 0m) with { BranchId = _here };
        await ApplyAsync(StockTransferApplier.EntryKind, cancelled);
        Store.Transfers.Single().Status.ShouldBe(StockTransferStatus.OnTheWay);

        var incoming = await IncomingAsync();
        await ApplyAsync(StockTransferApplier.EntryKind, FromOther(incoming, StockTransferEntryType.Cancellation, 0m));
        Store.Transfers.Single(t => t.Id == incoming).Status.ShouldBe(StockTransferStatus.Cancelled);
        await Should.ThrowAsync<ValidationException>(() =>
            Transfers.ReceiveAsync(new ReceiveStockTransferCommand(incoming, [new TransferQuantityInput(1, 50m)], false)));
    }
}

internal static class TransferApplierExtensions
{
    /// <summary>Applies a downloaded change the way the pull does: inside a unit of work.</summary>
    public static async Task ApplyInUnitAsync(this StockTransferApplier applier, FakeStore store, string kind, object payload)
    {
        var json = JsonSerializer.SerializeToElement(payload, TransferEntryPayload.Json);
        await store.ExecuteAsync(async ct => (await applier.ApplyAsync(new SyncChangeDto(1, kind, Guid.CreateVersion7(), 1, json), ct)).ShouldBeNull());
    }
}
