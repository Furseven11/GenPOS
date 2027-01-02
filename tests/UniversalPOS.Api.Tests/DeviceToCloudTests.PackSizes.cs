using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Api.Tests;

/// <summary>Two sizes of a sack on one product, from the portal and from a counter (docs/SPRINT-53.md).</summary>
public sealed partial class DeviceToCloudTests
{
    [Fact]
    public async Task Two_sizes_of_a_sack_reach_every_till_and_one_made_on_a_till_and_on_the_portal_is_the_same_unit()
    {
        var (a, code, ids) = await LinkedBusinessAsync("PK");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);

        Task<(Guid Kg, Guid Sack)> AddAsync(Guid item, string name, params PortalNewPack[] packs) => PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalNewProductHandler>();
            var form = await handler.FormAsync(actor);
            form.Units.ShouldAllBe(u => !u.IsSize);
            var (kg, sack) = (form.Units.Single(u => u.Code == "KG").Id, form.Units.Single(u => u.Code == "SACK").Id);
            await handler.CreateAsync(actor, new PortalProductNew(item, form.Sku, name, null, ProductType.Stock, kg, form.Taxes[0].Id, null, null, null, false,
                null, 47m, new Dictionary<Guid, decimal>(), [.. packs.Select(p => p with { UnitId = p.Quantity < 1 ? kg : sack })], []));
            return (kg, sack);
        });
        Guid Size(string c) => SeedIds.Unit(ids.TenantId, c);

        var feed = Guid.CreateVersion7();
        var (_, sack) = await AddAsync(feed, "Feed", new PortalNewPack(default, 0.5m, 25m, null), new PortalNewPack(default, 25m, 1150m, "SK-251"), new PortalNewPack(default, 50m, 2300m, null));
        await SyncAllAsync(a, b);
        foreach (var till in new[] { a, b })
        {
            (await TotalAsync(till, feed, Size("SACK-25-KG"), 2m)).ShouldBe(2300m);
            (await TotalAsync(till, feed, Size("SACK-50-KG"), 1m)).ShouldBe(2300m);
            (await TotalAsync(till, feed, Size("PACK-0-5-KG"), 1m)).ShouldBe(25m);
            (await In(till, sp => sp.GetRequiredService<ProductLookup>().FindByBarcodeAsync("SK-251")))!.UnitCode.ShouldBe("SACK 25 KG");
        }

        // A delivery of one size, and the Inventory value report, which counts in kilos.
        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var stock = sp.GetRequiredService<PortalStockHandler>();
            var delivery = Guid.CreateVersion7();
            await stock.ReceiveAsync(actor, new PortalDelivery(delivery, ids.BranchId, null, null, null, [new PortalReceiveLine("SK-251", 2m, 1000m)]));
            (await stock.DocumentAsync(actor, delivery)).Lines.ShouldHaveSingleItem().Unit.ShouldBe("SACK 25 KG");
            var report = await sp.GetRequiredService<PortalInventoryHandler>().GetAsync(actor,
                new PortalInventoryFilter(ids.BranchId, PortalPeriodKind.Today, null, null, new PortalItemFilter("Feed"), InventoryShow.All));
            var row = report.Report.Rows.ShouldHaveSingleItem();
            (row.Unit, row.Added, row.Ending, row.Value).ShouldBe(("KG", 50m, 50m, 2000m));
            return true;
        });
        await SyncAllAsync(a, b);

        // A product that has a plain sack gets a second size on a till, while the portal makes the same size for another product.
        var rice = Guid.CreateVersion7();
        await AddAsync(rice, "Rice", new PortalNewPack(default, 50m, 2500m, null));
        await SyncAllAsync(a, b);
        await In(b, async sp =>
        {
            await sp.GetRequiredService<ProductManagementHandler>().AddPackSizeAsync(new AddPackSizeCommand(rice, sack, 10m));
            await sp.GetRequiredService<PriceManagementHandler>().SetPriceAsync(new SetPriceCommand(rice, Size("SACK-10-KG"), 520m));
            return true;
        });
        var corn = Guid.CreateVersion7();
        await AddAsync(corn, "Corn", new PortalNewPack(default, 10m, 400m, null), new PortalNewPack(default, 20m, 790m, null));
        await SyncAllAsync(b, a, b);
        (await TotalAsync(a, rice, Size("SACK-10-KG"), 1m)).ShouldBe(520m);
        (await TotalAsync(a, rice, sack, 1m)).ShouldBe(2500m);
        (await TotalAsync(b, corn, Size("SACK-10-KG"), 1m)).ShouldBe(400m);
        (await In(a, sp => sp.GetRequiredService<IUnitRepository>().ListAsync(ids.TenantId))).Count(u => u.Code == "SACK-10-KG").ShouldBe(1);

        // On the portal: both say their size, a third is added, and a size can't be made to hold something else.
        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalCatalogHandler>();
            async Task SaveAsync(Func<PortalProductDetails, PortalProductDetails> change)
            {
                var p = await handler.GetAsync(actor, rice, null);
                await handler.SaveAsync(actor, new PortalProductSave(rice, p.RowVersion, p.Name, p.ReceiptName, p.CategoryId, p.IsActive, new Dictionary<string, decimal?>(), change(p.Details!)));
            }

            (await handler.GetAsync(actor, rice, null)).UnitLabels.Values.Order(StringComparer.Ordinal).ShouldBe(["KG", "SACK 10 KG", "SACK 50 KG"]);
            await SaveAsync(d => d with { NewPacks = [new PortalNewPack(sack, 25m, 1260m, "SK-252, SK-253")] });
            var saved = await handler.GetAsync(actor, rice, null);
            saved.UnitLabels[Size("SACK-25-KG")].ShouldBe("SACK 25 KG");
            saved.Prices.First(c => c.StoreId is null && c.UnitId == Size("SACK-25-KG")).Amount.ShouldBe(1260m);
            saved.Details!.Barcodes.Count(c => c.UnitId == Size("SACK-25-KG")).ShouldBe(2);
            (await Should.ThrowAsync<PortalCatalogException>(() => SaveAsync(d => d with { NewPacks = [new PortalNewPack(sack, 25m, 1m, null)] }))).Message.ShouldBe("The product already has SACK 25 KG.");
            (await Should.ThrowAsync<PortalCatalogException>(() => SaveAsync(d => d with { Packs = [.. d.Packs.Select(x => x.Quantity == 10m ? x with { Quantity = 12m } : x)] })))
                .Message.ShouldContain("SACK 10 KG holds 10, not 12");
            (await Should.ThrowAsync<PortalCatalogException>(() => SaveAsync(d => d with { Packs = [.. d.Packs.Select(x => x.Quantity == 50m ? x with { Quantity = 10m } : x)] })))
                .Message.ShouldContain("already has SACK 10 KG");
            return true;
        });
        await SyncAllAsync(a, b);
        (await TotalAsync(b, rice, Size("SACK-25-KG"), 1m)).ShouldBe(1260m);
        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE tenant_id = @id AND processing_status <> 'processed'", ids.TenantId)).ShouldBe(0);
        (await CountAsync("SELECT COUNT(*) FROM reporting.units WHERE tenant_id = @id AND name LIKE 'SACK %'", ids.TenantId)).ShouldBe(4);
    }
}
