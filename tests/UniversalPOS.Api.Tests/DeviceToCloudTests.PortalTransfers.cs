using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Api.Tests;

/// <summary>Transfers made, received and settled on the portal, with a real counter in each branch (docs/SPRINT-37.md).</summary>
public sealed partial class DeviceToCloudTests
{
    private Task<bool> TransfersAsync(TwoStores s, Func<PortalTransferHandler, PortalActor, Task> work) => PortalAsync(s.TenantId, async (sp, actor) =>
    {
        await work(sp.GetRequiredService<PortalTransferHandler>(), actor);
        return true;
    });

    private Task<PortalTransferView> SeenAsync(TwoStores s, Guid id) =>
        PortalAsync(s.TenantId, (sp, actor) => sp.GetRequiredService<PortalTransferHandler>().GetAsync(actor, id));

    private async Task<Guid> SendHereAsync(TwoStores s, decimal quantity, string item = "Rice · SACK of 25 KG · RICE", bool back = false)
    {
        var id = Guid.CreateVersion7();
        await TransfersAsync(s, (h, actor) => h.SendAsync(actor, new PortalTransferNew(id, back ? s.SecondId : s.MainId, back ? s.MainId : s.SecondId, "Truck 1",
            [new PortalTransferLine(item, quantity)])));
        return id;
    }

    private static PortalTransferCount Counted(Guid transfer, decimal kilos, bool more = false) =>
        new(Guid.CreateVersion7(), transfer, [new PortalTransferQuantity(1, kilos, InBaseUnit: true)], more);

    private async Task<string> RefusedAsync(TwoStores s, Func<PortalTransferHandler, PortalActor, Task> work) =>
        (await Should.ThrowAsync<PortalCatalogException>(() => TransfersAsync(s, work))).Message;

    /// <summary>Every counter shows the same stock as the server, and no kilo appears or disappears.</summary>
    private async Task StockShouldBeAsync(TwoStores s, decimal main, decimal second)
    {
        foreach (var till in new[] { s.Main, s.Second, s.Main })
        {
            await SyncAsync(till);
        }

        (await OnHandAsync(s.Main, s.Rice), await OnHandAsync(s.Second, s.Rice)).ShouldBe((main, second));
        foreach (var (store, stock) in new[] { (s.MainId, main), (s.SecondId, second) })
        {
            (await PortalAsync(s.TenantId, (sp, actor) => sp.GetRequiredService<PortalStockHandler>().ItemAsync(actor, store, s.Rice, null))).Item.OnHand.ShouldBe(stock);
        }

        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE tenant_id = @id AND processing_status <> 'processed'", s.TenantId)).ShouldBe(0);
    }

    [Fact]
    public async Task A_transfer_sent_on_the_portal_is_received_on_a_counter_and_settled_on_the_portal()
    {
        var s = await TwoStoresAsync();
        var form = await PortalAsync(s.TenantId, (sp, actor) => sp.GetRequiredService<PortalTransferHandler>().FormAsync(actor, s.MainId, null));
        form.InStock.ShouldBe(new Dictionary<string, string> { ["Rice · KG · RICE"] = "100 KG", ["Rice · SACK of 25 KG · RICE"] = "4 SACK (100 KG)" }, ignoreOrder: true);
        (await PortalAsync(s.TenantId, (sp, actor) => sp.GetRequiredService<PortalTransferHandler>().FormAsync(actor, s.SecondId, null))).Items.Choices.ShouldBeEmpty();

        var id = Guid.CreateVersion7();
        var input = new PortalTransferNew(id, s.MainId, s.SecondId, "Truck 1", [new PortalTransferLine("Rice · SACK of 25 KG · RICE", 2m)]);
        await TransfersAsync(s, (h, actor) => h.SendAsync(actor, input));
        await TransfersAsync(s, (h, actor) => h.SendAsync(actor, input)); // the same form sent twice
        await StockShouldBeAsync(s, 50m, 0m);

        // Both counters show it like any other transfer; the sending one can't cancel or put back what it did not send.
        var there = await ViewAsync(s.Second, id);
        (there.Number, there.FromStore, there.SentByName, there.Status, there.CanReceive, there.Lines.Single().Sent)
            .ShouldBe(("TRF-WEB-000001", "Main Store", PortalTransferHandler.By, StockTransferStatus.OnTheWay, true, 50m));
        (await In(s.Second, sp => sp.GetRequiredService<StockTransferQueries>().ToReceiveAsync())).ShouldBe(1);
        (await ViewAsync(s.Main, id)).CanCancel.ShouldBeFalse();
        await Should.ThrowAsync<ValidationException>(() => In(s.Main, sp => sp.GetRequiredService<StockTransferHandler>().CancelAsync(new CancelStockTransferCommand(id))));

        // 40 of the 50 kilos arrive.
        await ReceiveAsync(s.Second, id, 40m);
        await StockShouldBeAsync(s, 50m, 40m);
        var view = await SeenAsync(s, id);
        (view.Transfer.Status, view.CanSettle, view.CanCancel, view.Transfer.Lines[0].Open.Value).ShouldBe((StockTransferStatus.Difference, true, false, 10m));
        (await RefusedAsync(s, (h, actor) => h.CancelAsync(actor, id, Guid.CreateVersion7()))).ShouldContain("already received");
        (await RefusedAsync(s, (h, actor) => h.SettleAsync(actor, Counted(id, 11m), putBack: true))).ShouldContain("Only 10 KG of Rice is missing");

        // Six were never loaded, four are gone.
        var back = Counted(id, 6m);
        await TransfersAsync(s, (h, actor) => h.SettleAsync(actor, back, putBack: true));
        await TransfersAsync(s, (h, actor) => h.SettleAsync(actor, back, putBack: true));
        await TransfersAsync(s, (h, actor) => h.SettleAsync(actor, Counted(id, 4m), putBack: false));
        await StockShouldBeAsync(s, 56m, 40m);
        foreach (var till in new[] { s.Main, s.Second })
        {
            var last = await ViewAsync(till, id);
            (last.Status, last.Lines.Single().PutBack, last.Lines.Single().Lost, last.Problem).ShouldBe((StockTransferStatus.Completed, 6m, 4m, StockTransferProblem.None));
        }

        // The counters keep the cost it left with, and work with the goods as usual.
        (await StockOfAsync(s.Second))[s.Rice].Cost.ShouldBe(52m);
        await SellOneItemAsync(s.Second, s.Rice, SeedIds.For(s.TenantId, "unit:KG"), 25m);
        await StockShouldBeAsync(s, 56m, 15m);
    }

    [Fact]
    public async Task A_transfer_sent_on_a_counter_is_received_and_settled_on_the_portal()
    {
        var s = await TwoStoresAsync();
        var sent = await SendAsync(s, 2m);
        await SyncAsync(s.Main);
        var id = sent.TransferId;
        (await SeenAsync(s, id)).ShouldSatisfyAllConditions(v => v.CanReceive.ShouldBeTrue(), v => v.CanCancel.ShouldBeFalse());
        (await RefusedAsync(s, (h, actor) => h.CancelAsync(actor, id, Guid.CreateVersion7()))).ShouldContain("Cancel it there");
        (await RefusedAsync(s, (h, actor) => h.ReceiveAsync(actor, Counted(id, 51m)))).ShouldContain("Only 50 KG of Rice is still expected");

        await TransfersAsync(s, (h, actor) => h.ReceiveAsync(actor, new PortalTransferCount(Guid.CreateVersion7(), id, [new PortalTransferQuantity(1, 1m, InBaseUnit: false)], true)));
        (await SeenAsync(s, id)).Transfer.Status.ShouldBe(StockTransferStatus.PartlyReceived);
        await TransfersAsync(s, (h, actor) => h.ReceiveAsync(actor, Counted(id, 20m)));
        await StockShouldBeAsync(s, 50m, 45m);
        (await ViewAsync(s.Second, id)).Status.ShouldBe(StockTransferStatus.Difference);

        await TransfersAsync(s, (h, actor) => h.SettleAsync(actor, Counted(id, 5m), putBack: true));
        await StockShouldBeAsync(s, 55m, 45m);
        (await ViewAsync(s.Main, id)).Status.ShouldBe(StockTransferStatus.Completed);
    }

    [Fact]
    public async Task The_portal_cancels_its_own_transfer_and_corrects_one_that_was_received_twice()
    {
        var s = await TwoStoresAsync();
        var called = await SendHereAsync(s, 1m);
        await StockShouldBeAsync(s, 75m, 0m);
        await TransfersAsync(s, (h, actor) => h.CancelAsync(actor, called, Guid.CreateVersion7()));
        await StockShouldBeAsync(s, 100m, 0m);
        (await ViewAsync(s.Second, called)).ShouldSatisfyAllConditions(v => v.Status.ShouldBe(StockTransferStatus.Cancelled), v => v.CanReceive.ShouldBeFalse());
        (await RefusedAsync(s, (h, actor) => h.ReceiveAsync(actor, Counted(called, 25m)))).ShouldContain("cancelled this transfer");

        // The counter received it without internet; the owner, who can't know, receives it on the portal too.
        var twice = await SendHereAsync(s, 1m);
        await SyncAsync(s.Second);
        await ReceiveAsync(s.Second, twice, 25m);
        await TransfersAsync(s, (h, actor) => h.ReceiveAsync(actor, Counted(twice, 25m)));
        await StockShouldBeAsync(s, 75m, 50m);
        var flagged = await SeenAsync(s, twice);
        flagged.Transfer.Problem.ShouldBe(StockTransferProblem.ReceivedTwice);
        var mine = flagged.Transfer.Entries.Single(e => e.UserName == PortalTransferHandler.By);
        flagged.CanTakeBack(mine).ShouldBeTrue();
        await TransfersAsync(s, (h, actor) => h.TakeBackAsync(actor, twice, mine.Id, Guid.CreateVersion7()));
        (await RefusedAsync(s, (h, actor) => h.TakeBackAsync(actor, twice, mine.Id, Guid.CreateVersion7()))).ShouldContain("can't be changed");
        await StockShouldBeAsync(s, 75m, 25m);
        (await ViewAsync(s.Second, twice)).ShouldSatisfyAllConditions(v => v.Status.ShouldBe(StockTransferStatus.Completed), v => v.Problem.ShouldBe(StockTransferProblem.None));

        // Received on the counter and uploaded, but not filed yet: the portal waits instead of receiving it again.
        var racing = await SendHereAsync(s, 1m);
        await SyncAsync(s.Second);
        await ReceiveAsync(s.Second, racing, 25m);
        (await s.Second.GetRequiredService<ISyncService>().SyncNowAsync()).Error.ShouldBeNull();
        foreach (var step in new Func<PortalTransferHandler, PortalActor, Task>[]
                 { (h, actor) => h.ReceiveAsync(actor, Counted(racing, 25m)), (h, actor) => h.CancelAsync(actor, racing, Guid.CreateVersion7()) })
        {
            (await RefusedAsync(s, step)).ShouldContain("Open it again in a moment");
        }

        await ProcessInboxAsync();
        await StockShouldBeAsync(s, 50m, 50m);
    }

    [Fact]
    public async Task Transfers_that_make_no_sense_are_refused_and_nothing_moves()
    {
        var s = await TwoStoresAsync();
        async Task Refused(string why, Guid from, Guid to, params PortalTransferLine[] lines) =>
            (await RefusedAsync(s, (h, actor) => h.SendAsync(actor, new PortalTransferNew(Guid.CreateVersion7(), from, to, null, lines)))).ShouldContain(why);

        await Refused("only 100 KG in stock at Main Store now, so 125 KG", s.MainId, s.SecondId, new PortalTransferLine("Rice · SACK of 25 KG · RICE", 5m));
        await Refused("only 100 KG in stock", s.MainId, s.SecondId, new PortalTransferLine("Rice · SACK of 25 KG · RICE", 3m), new PortalTransferLine("Rice · KG · RICE", 26m));
        await Refused("only 0 KG in stock at Branch 2", s.SecondId, s.MainId, new PortalTransferLine("4800000000019", 1m));
        await Refused("another branch", s.MainId, s.MainId, new PortalTransferLine("Rice · KG · RICE", 1m));
        await Refused("Choose the branch to send to", s.MainId, Guid.CreateVersion7(), new PortalTransferLine("Rice · KG · RICE", 1m));
        await Refused("at least one item", s.MainId, s.SecondId);
        await Refused("more than zero", s.MainId, s.SecondId, new PortalTransferLine("Rice · KG · RICE", 0m));
        await Refused("not one of your stock items", s.MainId, s.SecondId, new PortalTransferLine("Corn", 1m));

        // Another business sees and touches none of it.
        var id = await SendHereAsync(s, 1m);
        var other = await TwoStoresAsync();
        await Should.ThrowAsync<PortalNotFoundException>(() => SeenAsync(other, id));
        await Should.ThrowAsync<PortalNotFoundException>(() => TransfersAsync(other, (h, actor) => h.ReceiveAsync(actor, Counted(id, 25m))));
        await StockShouldBeAsync(s, 75m, 0m);

        // Two people send the last sacks at the same moment: one of them is refused.
        var sends = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try
            {
                await SendHereAsync(s, 2m);
                return true;
            }
            catch (PortalCatalogException)
            {
                return false;
            }
        }));
        sends.Count(ok => ok).ShouldBe(1);
        await StockShouldBeAsync(s, 25m, 0m);
        (await CountAsync("SELECT COUNT(DISTINCT payload->>'number') FROM sync.transfer_events WHERE tenant_id = @id AND kind = 'transfer_sent'", s.TenantId)).ShouldBe(2);
    }
}
