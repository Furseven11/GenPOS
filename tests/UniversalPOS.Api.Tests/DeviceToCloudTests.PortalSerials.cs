using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>Items with serial numbers handled on the portal, with real counters (docs/SPRINT-38.md).</summary>
public sealed partial class DeviceToCloudTests
{
    private const string Gpu = "RTX 4060 · PC · GPU";

    private Task<T> SerialsAsync<T>(Guid tenant, Func<PortalSerialHandler, PortalActor, Task<T>> work) =>
        PortalAsync(tenant, (sp, actor) => work(sp.GetRequiredService<PortalSerialHandler>(), actor));

    private Task<string> StockHereAsync(Guid tenant, Func<PortalStockHandler, PortalActor, Task<string>> work) =>
        PortalAsync(tenant, (sp, actor) => work(sp.GetRequiredService<PortalStockHandler>(), actor));

    private async Task<string> NoAsync(Func<Task> work) => (await Should.ThrowAsync<PortalCatalogException>(work)).Message;

    private Task<string> DeliverAsync(TwoStores s, Guid id, decimal? quantity, string serials, Guid? store = null) => StockHereAsync(s.TenantId, (h, actor) =>
        h.ReceiveAsync(actor, new PortalDelivery(id, store ?? s.MainId, "PC Supplier", "DR-9", null, [new PortalReceiveLine(Gpu, quantity, 15000m, null, serials)])));

    /// <summary>What every counter and the portal say of a unit, after all of them synced.</summary>
    private async Task UnitShouldBeAsync(TwoStores s, ServiceProvider till, Guid gpu, string serial, SerialState state)
    {
        await SyncAsync(till);
        (await LocalUnitAsync(till, serial)).State.ShouldBe(state, serial);
        var store = till == s.Second ? s.SecondId : s.MainId;
        (await SerialsAsync(s.TenantId, (h, actor) => h.GetAsync(actor, store, gpu, serial))).Unit.State.ShouldBe(state, serial);
    }

    private async Task GpusShouldBeAsync(TwoStores s, Guid gpu, decimal main, decimal second)
    {
        foreach (var till in new[] { s.Main, s.Second, s.Main })
        {
            await SyncAsync(till);
        }

        (await OnHandAsync(s.Main, gpu), await OnHandAsync(s.Second, gpu)).ShouldBe((main, second));
        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE tenant_id = @id AND processing_status <> 'processed'", s.TenantId)).ShouldBe(0);
    }

    [Fact]
    public async Task Serials_of_a_portal_delivery_reach_the_counters_and_a_sold_one_stops_the_cancelling()
    {
        var (s, counter, gpu, pc) = await GadgetStoresAsync();
        var id = Guid.CreateVersion7();
        // No quantity typed: as many as were scanned. The same form twice counts once.
        await DeliverAsync(s, id, null, "gpu-010\nGPU 011\n");
        await DeliverAsync(s, id, null, "gpu-010\nGPU 011\n");
        foreach (var till in new[] { s.Main, counter })
        {
            await UnitShouldBeAsync(s, till, gpu, "GPU-010", SerialState.InStock);
            await UnitShouldBeAsync(s, till, gpu, "GPU011", SerialState.InStock);
        }

        (await CountAsync("SELECT COUNT(*) FROM reporting.serial_entries WHERE tenant_id = @id AND serial = 'GPU-010'", s.TenantId)).ShouldBe(1);
        await GpusShouldBeAsync(s, gpu, 4m, 0m);
        var shown = await PortalAsync(s.TenantId, (sp, actor) => sp.GetRequiredService<PortalStockHandler>().DocumentAsync(actor, id));
        shown.Lines.Single().Serials.ShouldBe(["GPU-010", "GPU011"], ignoreOrder: true);
        var unit = await SerialsAsync(s.TenantId, (h, actor) => h.GetAsync(actor, s.MainId, gpu, "gpu-010"));
        (unit.Unit.Supplier, unit.Unit.Steps.Single().Who, unit.Unit.Steps.Single().Number).ShouldBe(("PC Supplier", PortalTransferHandler.By, "WEB-000001"));

        // Refused, and nothing of it is saved.
        (await NoAsync(() => DeliverAsync(s, Guid.CreateVersion7(), 2m, "GPU-012\nGPU-001"))).ShouldContain("GPU-001 is already in stock");
        (await NoAsync(() => DeliverAsync(s, Guid.CreateVersion7(), 1m, "GPU-001", s.SecondId))).ShouldContain("is in stock at Main Store. Send it here with a transfer");
        (await NoAsync(() => DeliverAsync(s, Guid.CreateVersion7(), 1m, "GPU-013\nGPU-014"))).ShouldContain("the quantity is 1 but there are 2 serial numbers");
        (await NoAsync(() => DeliverAsync(s, Guid.CreateVersion7(), 2m, "GPU-013\ngpu-013"))).ShouldContain("scanned twice");
        (await NoAsync(() => DeliverAsync(s, Guid.CreateVersion7(), null, ""))).ShouldContain("Type the quantity of RTX 4060");
        (await CountAsync("SELECT COUNT(*) FROM reporting.serial_entries WHERE tenant_id = @id AND serial LIKE 'GPU-01%'", s.TenantId)).ShouldBe(1);

        // The counter sells one of them; the delivery can't be cancelled any more. Another one can.
        await SellUnitAsync(counter, gpu, pc, "GPU-010");
        await SyncAsync(counter);
        await UnitShouldBeAsync(s, s.Main, gpu, "GPU-010", SerialState.Sold);
        (await NoAsync(() => StockHereAsync(s.TenantId, (h, actor) => h.CancelAsync(actor, id)))).ShouldContain("GPU-010");
        var second = Guid.CreateVersion7();
        await DeliverAsync(s, second, 3m, "GPU-020"); // two without a serial number
        await StockHereAsync(s.TenantId, (h, actor) => h.CancelAsync(actor, second));
        await UnitShouldBeAsync(s, counter, gpu, "GPU-020", SerialState.Removed);
        await GpusShouldBeAsync(s, gpu, 3m, 0m);

        // Another business sees none of it.
        var other = await TwoStoresAsync();
        await Should.ThrowAsync<PortalNotFoundException>(() => SerialsAsync(other.TenantId, (h, actor) => h.GetAsync(actor, s.MainId, gpu, "GPU-010")));
        (await SerialsAsync(other.TenantId, (h, actor) => h.ListAsync(actor, s.MainId, PortalSerialShow.All, "GPU"))).Units.ShouldBeEmpty();
    }

    [Fact]
    public async Task Corrections_name_their_units_and_the_list_can_be_put_right()
    {
        var (s, counter, gpu, pc) = await GadgetStoresAsync();
        Task<string> Correct(PortalCorrectionKind kind, decimal? quantity, string? serials) => StockHereAsync(s.TenantId, (h, actor) =>
            h.CorrectAsync(actor, new PortalCorrection(Guid.CreateVersion7(), s.MainId, gpu, kind, pc, quantity, 0, AdjustmentReason.Damage, null, serials)));
        async Task<Guid> Last() => await PortalAsync(s.TenantId, async (sp, actor) =>
            (await sp.GetRequiredService<PortalStockHandler>().ItemAsync(actor, s.MainId, gpu, null)).History[0].DocumentId!.Value);

        await Correct(PortalCorrectionKind.TakeOut, null, "GPU-002");
        await UnitShouldBeAsync(s, counter, gpu, "GPU-002", SerialState.Removed);
        await Should.ThrowAsync<ValidationException>(() => SellUnitAsync(counter, gpu, pc, "GPU-002"));
        await GpusShouldBeAsync(s, gpu, 1m, 0m);
        (await NoAsync(() => Correct(PortalCorrectionKind.TakeOut, 1m, null))).ShouldContain("choose the serial number of each unit");
        (await NoAsync(() => Correct(PortalCorrectionKind.TakeOut, 1m, "GPU-002"))).ShouldContain("GPU-002");

        // Cancelled: the unit is back.
        var taken = await Last();
        await StockHereAsync(s.TenantId, (h, actor) => h.CancelAsync(actor, taken));
        await UnitShouldBeAsync(s, counter, gpu, "GPU-002", SerialState.InStock);

        // Two found, one of them with a serial number; the other gets its number later.
        await Correct(PortalCorrectionKind.Add, 2m, "GPU-030");
        var view = await PortalAsync(s.TenantId, (sp, actor) => sp.GetRequiredService<PortalStockHandler>().ItemAsync(actor, s.MainId, gpu, null));
        (view.Item.OnHand, view.Here.Count, view.Unlisted).ShouldBe((4m, 3, 1m));
        (await SerialsAsync(s.TenantId, (h, actor) => h.RegisterAsync(actor, s.MainId, gpu, "gpu-031"))).ShouldBe(1);
        await UnitShouldBeAsync(s, s.Main, gpu, "GPU-031", SerialState.InStock);
        await GpusShouldBeAsync(s, gpu, 4m, 0m);

        // Typed wrong: off the list, the quantity stays.
        await SerialsAsync(s.TenantId, async (h, actor) => { await h.TakeOffAsync(actor, s.MainId, gpu, "GPU-031", "Typed wrong"); return true; });
        await UnitShouldBeAsync(s, counter, gpu, "GPU-031", SerialState.Removed);
        await GpusShouldBeAsync(s, gpu, 4m, 0m);

        // Set aside for a customer on a counter: not to be taken out or sent.
        await In(counter, sp => sp.GetRequiredService<ReservationHandler>().CreateAsync(new CreateReservationCommand(false, null, "Ana", null,
            [new AgreedLineInput(gpu, pc, 1m, Serials: ["GPU-001"])], null, null, new DepositInput(5000m, "CASH", 5000m))));
        await SyncAsync(counter);
        (await NoAsync(() => Correct(PortalCorrectionKind.TakeOut, 1m, "GPU-001"))).ShouldContain("set aside for Ana");

        // Two people take the same unit at the same moment: one of them is refused.
        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try { await Correct(PortalCorrectionKind.TakeOut, 1m, "GPU-030"); return true; }
            catch (PortalCatalogException) { return false; }
        }));
        both.Count(ok => ok).ShouldBe(1);
        await GpusShouldBeAsync(s, gpu, 3m, 0m);
    }

    [Fact]
    public async Task Serials_travel_with_transfers_made_received_and_settled_on_the_portal()
    {
        var (s, counter, gpu, pc) = await GadgetStoresAsync();
        await DeliverAsync(s, Guid.CreateVersion7(), 4m, "GPU-003\nGPU-004"); // six in all, two of them without a number
        var form = await PortalAsync(s.TenantId, (sp, actor) => sp.GetRequiredService<PortalTransferHandler>().FormAsync(actor, s.MainId, null));
        form.Units.Select(u => u.Serial).ShouldBe(["GPU-001", "GPU-002", "GPU-003", "GPU-004"], ignoreOrder: true);
        async Task<Guid> Send(decimal? quantity, string serials)
        {
            var id = Guid.CreateVersion7();
            await TransfersAsync(s, (h, actor) => h.SendAsync(actor, new PortalTransferNew(id, s.MainId, s.SecondId, null, [new PortalTransferLine(Gpu, quantity, serials)])));
            return id;
        }

        (await RefusedAsync(s, (h, actor) => h.SendAsync(actor, new PortalTransferNew(Guid.CreateVersion7(), s.MainId, s.SecondId, null, [new PortalTransferLine(Gpu, 3m)]))))
            .ShouldContain("choose the serial number of each unit (0 of 3 chosen; 2 in stock have none)");
        (await RefusedAsync(s, (h, actor) => h.SendAsync(actor, new PortalTransferNew(Guid.CreateVersion7(), s.MainId, s.SecondId, null, [new PortalTransferLine(Gpu, 1m, "GPU-999")]))))
            .ShouldContain("not on this branch's list");

        // Three named and one without a number; the counter there receives two of them, the portal one more, the last one is settled.
        var id = await Send(4m, "GPU-001\nGPU-002\nGPU-003");
        await UnitShouldBeAsync(s, counter, gpu, "GPU-001", SerialState.Moved);
        await SyncAsync(s.Second);
        (await ViewAsync(s.Second, id)).Lines.Single().Sent.ShouldBe(4m);
        await In(s.Second, sp => sp.GetRequiredService<StockTransferHandler>().ReceiveAsync(new ReceiveStockTransferCommand(id,
            [new TransferQuantityInput(1, 2m, ["GPU-001"])], MoreComing: true)));
        await SyncAsync(s.Second);
        (await SeenAsync(s, id)).Transfer.SerialsOpen(1).ShouldBe(["GPU-002", "GPU-003"]);
        PortalTransferCount One(decimal quantity, params string[] units) => new(Guid.CreateVersion7(), id, [new PortalTransferQuantity(1, quantity, true, units)]);
        (await RefusedAsync(s, (h, actor) => h.ReceiveAsync(actor, One(1m)))).ShouldContain("tick the serial number of each unit");
        (await RefusedAsync(s, (h, actor) => h.ReceiveAsync(actor, One(1m, "GPU-001")))).ShouldContain("already counted");
        await TransfersAsync(s, (h, actor) => h.ReceiveAsync(actor, One(1m, "GPU-002")));
        await UnitShouldBeAsync(s, s.Second, gpu, "GPU-001", SerialState.InStock);
        await UnitShouldBeAsync(s, s.Second, gpu, "GPU-002", SerialState.InStock);
        await TransfersAsync(s, (h, actor) => h.SettleAsync(actor, One(1m, "GPU-003"), putBack: true));
        await UnitShouldBeAsync(s, counter, gpu, "GPU-003", SerialState.InStock);
        await GpusShouldBeAsync(s, gpu, 3m, 3m);
        await SellUnitAsync(s.Second, gpu, pc, "GPU-002");
        await SyncAsync(s.Second);

        // Lost on the way.
        id = await Send(null, "GPU-003");
        await TransfersAsync(s, (h, actor) => h.ReceiveAsync(actor, new PortalTransferCount(Guid.CreateVersion7(), id, [])));
        await TransfersAsync(s, (h, actor) => h.SettleAsync(actor, One(1m, "GPU-003"), putBack: false));
        await UnitShouldBeAsync(s, counter, gpu, "GPU-003", SerialState.Removed);

        // Called off.
        id = await Send(1m, "GPU-004");
        await TransfersAsync(s, (h, actor) => h.CancelAsync(actor, id, Guid.CreateVersion7()));
        await UnitShouldBeAsync(s, counter, gpu, "GPU-004", SerialState.InStock);
        await GpusShouldBeAsync(s, gpu, 2m, 2m);
    }

    [Fact]
    public async Task A_unit_received_twice_stays_in_stock_when_one_receipt_is_taken_back()
    {
        var (s, _, gpu, pc) = await GadgetStoresAsync();
        foreach (var (serial, onPortal) in new[] { ("GPU-001", true), ("GPU-002", false) })
        {
            var sent = Guid.CreateVersion7();
            await TransfersAsync(s, (h, actor) => h.SendAsync(actor, new PortalTransferNew(sent, s.MainId, s.SecondId, null, [new PortalTransferLine(Gpu, null, serial)])));
            await SyncAsync(s.Second);
            await ReceiveAsync(s.Second, sent, 1m);
            await TransfersAsync(s, (h, actor) => h.ReceiveAsync(actor, new PortalTransferCount(Guid.CreateVersion7(), sent, [new PortalTransferQuantity(1, 1m, true, [serial])])));
            await SyncAsync(s.Second);
            var view = await SeenAsync(s, sent);
            view.Transfer.Problem.ShouldBe(StockTransferProblem.ReceivedTwice);
            var mine = view.Transfer.Entries.Single(e => e.UserName == PortalTransferHandler.By).Id;
            var theirs = view.Transfer.Entries.Single(e => e.UserName != PortalTransferHandler.By).Id;
            if (onPortal)
            {
                await TransfersAsync(s, (h, actor) => h.TakeBackAsync(actor, sent, mine, Guid.CreateVersion7()));
            }
            else
            {
                await In(s.Second, sp => sp.GetRequiredService<StockTransferHandler>().ReverseReceiptAsync(new ReverseTransferReceiptCommand(sent, theirs)));
            }

            await UnitShouldBeAsync(s, s.Second, gpu, serial, SerialState.InStock);
        }

        await GpusShouldBeAsync(s, gpu, 0m, 2m);
        await SellUnitAsync(s.Second, gpu, pc, "GPU-001");
    }

    [Fact]
    public async Task Serial_numbers_and_warranty_are_set_on_the_portal_and_the_counters_ask_for_them()
    {
        var (s, _, _, pc) = await GadgetStoresAsync();
        var phone = Guid.CreateVersion7();
        await PortalAsync(s.TenantId, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalNewProductHandler>();
            var form = await handler.FormAsync(actor);
            await handler.CreateAsync(actor, new PortalProductNew(phone, "A55", "Phone A55", null, ProductType.Stock, pc, form.Taxes.Single(t => t.Code == "VAT").Id, null, null,
                null, false, null, 20000m, new Dictionary<Guid, decimal>(), [], [], Gadget: new PortalGadget(SerialTracking.Imei, "8 GB, 256 GB", 7, 12, WarrantyBy.ServiceCenter)));
            return true;
        });
        async Task<Product> Local()
        {
            await SyncAsync(s.Main);
            return await In(s.Main, sp => sp.GetRequiredService<LocalDbContext>().Products.AsNoTracking().SingleAsync(p => p.Id == phone));
        }

        var made = await Local();
        (made.SerialTracking, made.Specs, made.Warranty, made.Areas)
            .ShouldBe((SerialTracking.Imei, "8 GB, 256 GB", new WarrantyTerms(7, 12, WarrantyBy.ServiceCenter), BusinessArea.Gadgets));

        async Task Save(PortalGadget? gadget) => await PortalAsync(s.TenantId, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalCatalogHandler>();
            var p = await handler.GetAsync(actor, phone, null);
            p.ShowGadget.ShouldBeTrue();
            await handler.SaveAsync(actor, new PortalProductSave(phone, p.RowVersion, p.Name, p.ReceiptName, p.CategoryId, p.IsActive, new Dictionary<string, decimal?>(),
                p.Details! with { Gadget = gadget }));
            return true;
        });
        var version = made.RowVersion;
        await Save(null);
        await Save(new PortalGadget(SerialTracking.Imei, "8 GB, 256 GB", 7, 12, WarrantyBy.ServiceCenter));
        (await Local()).RowVersion.ShouldBe(version); // nothing changed, nothing written
        await Save(new PortalGadget(SerialTracking.DualImei, null, null, null, null));
        var dual = await Local();
        (dual.SerialTracking, dual.Specs, dual.Warranty, dual.Areas).ShouldBe((SerialTracking.DualImei, null, null, BusinessArea.Gadgets));

        // Two IMEIs of one phone, on one row.
        var delivery = Guid.CreateVersion7();
        Task Deliver(string serials) => StockHereAsync(s.TenantId, (h, actor) =>
            h.ReceiveAsync(actor, new PortalDelivery(delivery, s.MainId, null, null, null, [new PortalReceiveLine("Phone A55 · PC · A55", null, 15000m, null, serials)])));
        (await NoAsync(() => Deliver("490154203237518 / 490154203237519"))).ShouldContain("not a valid IMEI");
        await Deliver("490154203237518 / 356938035643809");
        await SyncAsync(s.Main);
        (await In(s.Main, sp => sp.GetRequiredService<SerialHandler>().FindOnlineAsync("356938035643809"))).Single().ProductName.ShouldBe("Phone A55");
        (await LocalUnitAsync(s.Main, "490154203237518")).Serial2.ShouldBe("356938035643809");

        await Save(new PortalGadget(SerialTracking.None, null, 0, 0, null));
        var plain = await Local();
        (plain.SerialTracking, plain.Areas, plain.Warranty!.IsNone).ShouldBe((SerialTracking.None, BusinessArea.Store, true));
    }
}
