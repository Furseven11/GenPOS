using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Api.Tests;

/// <summary>Quantity prices set on the portal are what the tills charge, and the tills' own changes show on the portal (docs/SPRINT-36.md).</summary>
public sealed partial class DeviceToCloudTests
{
    private static Task<decimal> TotalAsync(ServiceProvider till, Guid item, Guid unit, decimal quantity, PriceMode mode = PriceMode.Auto) =>
        In(till, async sp => (await sp.GetRequiredService<TillService>().PriceAsync(new CartInput(mode, [new CartLineInput(item, unit, quantity)]))).Total);

    private async Task SaveBreaksAsync(Guid tenant, Guid item, IReadOnlyList<PortalBreak> lines, IReadOnlyList<PortalBreak>? shown = null, decimal? price = null) =>
        await PortalAsync(tenant, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalCatalogHandler>();
            var p = await handler.GetAsync(actor, item, null);
            var prices = p.Prices.ToDictionary(c => $"{c.PriceListId}:{c.UnitId}", c => c.StoreId is null && c.UnitId == p.BaseUnitId ? price ?? c.Amount : c.Amount);
            await handler.SaveAsync(actor, new PortalProductSave(item, p.RowVersion, p.Name, p.ReceiptName, p.CategoryId, p.IsActive, prices,
                QuantityPrices: new PortalBreaksSave(lines, shown ?? p.QuantityPrices)));
            return true;
        });

    [Fact]
    public async Task Quantity_prices_from_the_portal_are_charged_on_every_till_and_the_tills_changes_come_back()
    {
        var (a, code, ids) = await LinkedBusinessAsync("QP");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);

        // Added with the product, for the kilo and for the sack.
        var item = Guid.CreateVersion7();
        var (kg, sack) = await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalNewProductHandler>();
            var form = await handler.FormAsync(actor);
            var (unit, pack) = (form.Units.Single(u => u.Code == "KG").Id, form.Units.Single(u => u.Code == "SACK").Id);
            await handler.CreateAsync(actor, new PortalProductNew(item, form.Sku, "Hog grower feed", null, ProductType.Stock, unit, form.Taxes[0].Id, null, null, null, false,
                null, 46m, new Dictionary<Guid, decimal>(), [new PortalNewPack(pack, 50m, 2150m, null)], [new PortalOpening(ids.BranchId, 1000m, 36m)],
                QuantityPrices: [new PortalBreak(unit, 25m, 44m), new PortalBreak(unit, 10m, 45m), new PortalBreak(pack, 5m, 2100m)]));
            return (unit, pack);
        });
        await SyncAllAsync(a, b);
        foreach (var till in new[] { a, b })
        {
            (await TotalAsync(till, item, kg, 9.5m)).ShouldBe(437m); // still the normal 46
            (await TotalAsync(till, item, kg, 10m)).ShouldBe(450m);
            (await TotalAsync(till, item, kg, 25m)).ShouldBe(1100m);
            (await TotalAsync(till, item, sack, 4m)).ShouldBe(8600m);
            (await TotalAsync(till, item, sack, 5m)).ShouldBe(10500m);
            (await TotalAsync(till, item, kg, 1m, PriceMode.WholesaleAll)).ShouldBe(45m);
        }

        // One changed, one removed, one added; the sack is left alone.
        await SaveBreaksAsync(ids.TenantId, item, [new PortalBreak(kg, 10m, 44.5m), new PortalBreak(kg, 50m, 43m), new PortalBreak(sack, 5m, 2100m)]);
        await SyncAllAsync(a, b);
        foreach (var till in new[] { a, b })
        {
            (await TotalAsync(till, item, kg, 25m)).ShouldBe(1112.5m);
            (await TotalAsync(till, item, kg, 50m)).ShouldBe(2150m);
            (await TotalAsync(till, item, sack, 5m)).ShouldBe(10500m);
        }

        // Changed on a till: the portal shows it, and a form opened before that does not undo it.
        var old = (await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalCatalogHandler>().GetAsync(actor, item, null))).QuantityPrices;
        await In(b, sp => sp.GetRequiredService<ProductSalesSetupHandler>().SetPriceBreaksAsync(new SetPriceBreaksCommand(item, kg, [new PriceBreakInput(12m, 44m)])));
        await SyncAllAsync(b, a);
        (await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalCatalogHandler>().GetAsync(actor, item, null))).QuantityPrices
            .ShouldBe([new PortalBreak(kg, 12m, 44m), new PortalBreak(sack, 5m, 2100m)]);
        await SaveBreaksAsync(ids.TenantId, item, old, old); // nothing typed: nothing changes
        (await Should.ThrowAsync<PortalCatalogException>(() => SaveBreaksAsync(ids.TenantId, item, [new PortalBreak(kg, 10m, 44m), .. old.Skip(1)], old))).Message
            .ShouldContain("changed on a counter");
        await SyncAllAsync(a, b);
        (await TotalAsync(a, item, kg, 12m)).ShouldBe(528m);

        // All removed: the normal price again.
        await SaveBreaksAsync(ids.TenantId, item, []);
        await SyncAllAsync(a, b);
        (await TotalAsync(a, item, kg, 50m)).ShouldBe(2300m);
        (await TotalAsync(b, item, sack, 5m)).ShouldBe(10750m);
        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE tenant_id = @id AND processing_status <> 'processed'", ids.TenantId)).ShouldBe(0);
    }

    [Fact]
    public async Task A_bundle_from_the_portal_is_charged_on_every_till_also_after_an_update_of_the_app()
    {
        var (a, code, ids) = await LinkedBusinessAsync("QB");
        var (item, pc) = await NewStockItemAsync(a, "580001");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "bea");
        await SaveBreaksAsync(ids.TenantId, item, [new PortalBreak(pc, 25m, 1020m, true), new PortalBreak(pc, 50m, 2030m, true)], price: 44m);
        await SyncAllAsync(a, b);
        foreach (var till in new[] { a, b })
        {
            (await TotalAsync(till, item, pc, 25m)).ShouldBe(1020m);
            (await TotalAsync(till, item, pc, 26m)).ShouldBe(1064m);
            (await TotalAsync(till, item, pc, 75m)).ShouldBe(3050m);
        }

        // A till that read the prices with an older version has them without the bundle price: the normal price, until it reads the list again.
        await In(b, async sp =>
        {
            var db = sp.GetRequiredService<UniversalPOS.Infrastructure.Sqlite.Persistence.LocalDbContext>();
            return await Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.ExecuteSqlRawAsync(db.Database,
                "UPDATE product_price_breaks SET bundle_total = NULL; DELETE FROM app_settings WHERE key = 'sync.pull_cursor';");
        });
        (await TotalAsync(b, item, pc, 26m)).ShouldBe(1144m);
        await SyncAllAsync(b);
        (await TotalAsync(b, item, pc, 26m)).ShouldBe(1064m);

        // Changed on a till, and seen on the portal.
        await In(b, sp => sp.GetRequiredService<ProductSalesSetupHandler>().SetPriceBreaksAsync(new SetPriceBreaksCommand(item, pc, [new PriceBreakInput(25m, 1000m, true)])));
        await SyncAllAsync(b, a);
        (await TotalAsync(a, item, pc, 50m)).ShouldBe(2000m);
        (await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalCatalogHandler>().GetAsync(actor, item, null))).QuantityPrices
            .ShouldBe([new PortalBreak(pc, 25m, 1000m, true)]);
        (await Should.ThrowAsync<PortalCatalogException>(() => SaveBreaksAsync(ids.TenantId, item, [new PortalBreak(pc, 25m, 40.8m, true)]))).Message
            .ShouldContain("Type the price of all 25 together");
    }

    [Fact]
    public async Task A_branch_with_a_lower_price_of_its_own_never_pays_more_for_buying_more()
    {
        var (a, _, ids) = await LinkedBusinessAsync("QL");
        var (item, pc) = await NewStockItemAsync(a, "570001");
        await SyncAllAsync(a);
        await SaveBreaksAsync(ids.TenantId, item, [new PortalBreak(pc, 10m, 45m), new PortalBreak(pc, 25m, 44m)], price: 46m);
        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalCatalogHandler>();
            var p = await handler.GetAsync(actor, item, null);
            var own = p.Prices.Single(c => c.StoreId == ids.BranchId && c.UnitId == pc);
            await handler.SaveAsync(actor, new PortalProductSave(item, p.RowVersion, p.Name, p.ReceiptName, p.CategoryId, p.IsActive,
                new Dictionary<string, decimal?> { [$"{own.PriceListId}:{pc}"] = 44.5m }));
            (await handler.GetAsync(actor, item, null)).QuantityNotes.ShouldHaveSingleItem().ShouldContain("The counter charges the lower price");
            return true;
        });
        await SyncAllAsync(a);

        (await TotalAsync(a, item, pc, 9m)).ShouldBe(400.5m);
        (await TotalAsync(a, item, pc, 10m)).ShouldBe(445m); // not 450
        (await TotalAsync(a, item, pc, 25m)).ShouldBe(1100m); // 44 is cheaper than the branch's 44.50
        (await TotalAsync(a, item, pc, 1m, PriceMode.WholesaleAll)).ShouldBe(44.5m);
        (await In(a, sp => sp.GetRequiredService<TillService>().PriceAsync(new CartInput(PriceMode.Auto, [new CartLineInput(item, pc, 10m)]))))
            .Lines.Single().BreakHint.ShouldBe("25+ ₱44");
    }

    [Fact]
    public async Task Quantity_prices_that_make_no_sense_are_refused_and_nothing_is_saved()
    {
        var (a, _, ids) = await LinkedBusinessAsync("QR");
        var (item, pc) = await NewStockItemAsync(a, "560001");
        await SyncAllAsync(a);
        await SaveBreaksAsync(ids.TenantId, item, [], price: 50m);

        async Task Refused(string why, decimal? price, params PortalBreak[] lines) =>
            (await Should.ThrowAsync<PortalCatalogException>(() => SaveBreaksAsync(ids.TenantId, item, lines, price: price))).Message.ShouldContain(why);

        await Refused("is not lower than the normal price of ₱50.00", null, new PortalBreak(pc, 10m, 50m));
        await Refused("is not lower than the normal price of ₱44.00", 44m, new PortalBreak(pc, 10m, 45m));
        await Refused("A larger quantity should have a lower price", null, new PortalBreak(pc, 10m, 45m), new PortalBreak(pc, 20m, 46m));
        await Refused("the same quantity", null, new PortalBreak(pc, 10m, 45m), new PortalBreak(pc, 10m, 44m));
        await Refused("takes at most 0 decimals", null, new PortalBreak(pc, 10.5m, 45m));
        await Refused("more than zero", null, new PortalBreak(pc, 10m, 0m));
        await Refused("At most 5", null, [.. Enumerable.Range(1, 6).Select(i => new PortalBreak(pc, i * 10m, 45m - i))]);
        await Refused("not sold by", null, new PortalBreak(Guid.CreateVersion7(), 10m, 45m));

        // Another business can't touch it.
        var (_, _, other) = await LinkedBusinessAsync("QS");
        await Should.ThrowAsync<PortalNotFoundException>(() => SaveBreaksAsync(other.TenantId, item, [new PortalBreak(pc, 10m, 45m)]));

        // Lowering the normal price below a quantity price already there.
        await SaveBreaksAsync(ids.TenantId, item, [new PortalBreak(pc, 10m, 45m)]);
        await Refused("Change one of the two", 40m, new PortalBreak(pc, 10m, 45m));
        await SyncAllAsync(a);
        (await TotalAsync(a, item, pc, 10m)).ShouldBe(450m);
        (await TotalAsync(a, item, pc, 9m)).ShouldBe(450m);
    }
}
