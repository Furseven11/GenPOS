using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>The owner chooses which branches sell a product; their counters follow (docs/SPRINT-44.md).</summary>
public sealed partial class DeviceToCloudTests
{
    [Fact]
    public async Task A_product_for_one_branch_shows_only_there_and_a_change_on_a_counter_keeps_it_so()
    {
        var s = await TwoStoresAsync();
        var id = Guid.CreateVersion7();
        async Task<string[]> ListAsync(ServiceProvider device)
        {
            await SyncAsync(device);
            return (await In(device, sp => sp.GetRequiredService<ProductLookup>().SearchAsync(null))).Select(p => p.Name).Order().ToArray();
        }

        await PortalAsync(s.TenantId, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalNewProductHandler>();
            var form = await handler.FormAsync(actor);
            await handler.CreateAsync(actor, new PortalProductNew(id, "KOPIKO", "Kopiko Brown", null, ProductType.Stock, form.Units.Single(u => u.Code == "PC").Id,
                form.Taxes.Single(t => t.Code == "VAT").Id, null, null, null, false, "8996001414002", 14m, new Dictionary<Guid, decimal>(), [], [], SoldAt: [s.SecondId]));
            return true;
        });
        (await ListAsync(s.Main)).ShouldBe(["Rice"]);
        (await ListAsync(s.Second)).ShouldBe(["Kopiko Brown", "Rice"]);

        // The counter of the other branch has the record (its barcode is taken), but doesn't sell it.
        (await In(s.Main, sp => sp.GetRequiredService<LocalDbContext>().Products.AsNoTracking().SingleAsync(p => p.Id == id))).IsSoldAt(s.MainId).ShouldBeFalse();

        // A counter changes the name and sends what it thinks of the branches too; the owner's choice stays.
        await In(s.Second, async sp =>
        {
            var p = await sp.GetRequiredService<LocalDbContext>().Products.AsNoTracking().SingleAsync(x => x.Id == id);
            (await sp.GetRequiredService<LocalDbContext>().Database.ExecuteSqlAsync($"UPDATE products SET sold_at = NULL")).ShouldBe(2);
            await sp.GetRequiredService<ProductManagementHandler>().UpdateAsync(new UpdateProductCommand(id, "Kopiko Brown 2n1", null, p.Type, p.TaxCategoryId, null, null, false));
        });
        await SyncAsync(s.Second);
        await ProcessInboxAsync();
        await PortalAsync(s.TenantId, async (sp, actor) =>
        {
            var p = await sp.GetRequiredService<PortalCatalogHandler>().GetAsync(actor, id, null);
            p.Name.ShouldBe("Kopiko Brown 2n1");
            p.SoldAt.ShouldBe([s.SecondId]);
            return true;
        });
        (await ListAsync(s.Main)).ShouldBe(["Rice"]);

        // An app from before this version kept the record without the branches: after its update it reads the list again.
        await In(s.Main, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            await db.Database.ExecuteSqlAsync($"UPDATE products SET sold_at = NULL");
            await db.Database.ExecuteSqlAsync($"DELETE FROM app_settings WHERE key = 'sync.pull_cursor'");
        });
        (await ListAsync(s.Main)).ShouldBe(["Rice"]);

        // All branches again.
        await PortalAsync(s.TenantId, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalCatalogHandler>();
            var p = await handler.GetAsync(actor, id, null);
            await handler.SaveAsync(actor, new PortalProductSave(id, p.RowVersion, p.Name, p.ReceiptName, p.CategoryId, p.IsActive, new Dictionary<string, decimal?>(), AllBranches: true));
            return true;
        });
        (await ListAsync(s.Main)).ShouldBe(["Kopiko Brown 2n1", "Rice"]);
    }
}
