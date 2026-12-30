using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>What the owner does on the portal arrives on real devices, and theirs on the portal (docs/SPRINT-23.md).</summary>
public sealed partial class DeviceToCloudTests
{
    private async Task<T> PortalAsync<T>(Guid tenant, Func<IServiceProvider, PortalActor, Task<T>> work)
    {
        await using var scope = factory.PortalScope(tenant);
        return await work(scope.ServiceProvider, new PortalActor(Guid.CreateVersion7(), tenant));
    }

    [Fact]
    public async Task A_product_added_on_the_portal_sells_on_every_till_with_its_packs_prices_and_opening_stock()
    {
        var (a, code, ids) = await LinkedBusinessAsync("PA");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);

        var id = Guid.CreateVersion7();
        var (pc, box) = await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalNewProductHandler>();
            var form = await handler.FormAsync(actor);
            form.Sku.ShouldBe("000001");
            var (unit, pack) = (form.Units.Single(u => u.Code == "PC").Id, form.Units.Single(u => u.Code == "BOX").Id);
            var input = new PortalProductNew(id, form.Sku, "Sardines 155g", null, ProductType.Stock, unit, form.Taxes.Single(t => t.Code == "VAT").Id, null,
                "Canned goods", null, true, "4800016641503", 25m, new Dictionary<Guid, decimal> { [ids.BranchId] = 26m }, [new PortalNewPack(pack, 24m, 580m, "14800016641500")],
                [new PortalOpening(ids.BranchId, 48m, 20m)]);
            await handler.CreateAsync(actor, input);
            await handler.CreateAsync(actor, input); // the same form sent twice
            return (unit, pack);
        });

        await SyncAllAsync(a, b);
        await ShouldAgreeAsync(ids.BranchId, a, b);
        foreach (var till in new[] { a, b })
        {
            (await StockOfAsync(till))[id].ShouldBe((48m, 20m, 1));
            await In(till, async sp =>
            {
                var db = sp.GetRequiredService<LocalDbContext>();
                var p = await db.Products.AsNoTracking().SingleAsync(x => x.Id == id);
                p.Name.ShouldBe("Sardines 155g");
                p.AllowPriceOverride.ShouldBeTrue();
                p.QuantityInBase(box).Value.ShouldBe(24m);
                p.Barcodes.Select(x => (x.Code, x.UnitId)).ShouldBe([("4800016641503", pc), ("14800016641500", box)], ignoreOrder: true);
                (await db.Categories.AsNoTracking().SingleAsync(c => c.Id == p.CategoryId)).Name.ShouldBe("Canned goods");
                var priced = await sp.GetRequiredService<Application.Sales.TillService>().PriceAsync(new Application.Sales.CartInput(Domain.Sales.PriceMode.Auto,
                    [new Application.Sales.CartLineInput(id, pc, 1m), new Application.Sales.CartLineInput(id, box, 1m)]));
                priced.Total.ShouldBe(606m); // the store's own price for the piece, the all-stores price for the box
                return true;
            });
        }

        // Sold on a till, seen on the portal.
        await SellOneItemAsync(b, id, box, 1m);
        await SyncAllAsync(b, a);
        (await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalStockHandler>().ItemAsync(actor, ids.BranchId, id, null)))
            .ShouldSatisfyAllConditions(v => v.Item.OnHand.ShouldBe(24m), v => v.History.Count.ShouldBe(2), v => v.History[0].Device.ShouldNotBeNull(),
                v => v.History[1].Device.ShouldBeNull(), v => v.History[1].Number.ShouldBe("WEB-000001"));
    }

    [Fact]
    public async Task A_delivery_a_count_and_a_low_stock_level_from_the_portal_reach_the_tills_and_agree_with_their_sales()
    {
        var (a, b, item, unit, branch) = await TwoTillsAsync("PB", 10m);
        var tenant = await TenantOfAsync(branch);
        await StockAsync(a, StockDocumentType.Delivery, item, unit, 2m, 10m); // not uploaded yet
        var delivery = Guid.CreateVersion7();
        await PortalAsync(tenant, async (sp, actor) =>
        {
            var stock = sp.GetRequiredService<PortalStockHandler>();
            var input = new PortalDelivery(delivery, branch, "Juan Trading", "DR 1001", null, [new PortalReceiveLine("700001", 10m, 16m)]);
            (await stock.ReceiveAsync(actor, input)).ShouldBe("WEB-000001");
            (await stock.ReceiveAsync(actor, input)).ShouldBe("WEB-000001");
            (await stock.ItemAsync(actor, branch, item, null)).Item.ShouldSatisfyAllConditions(i => i.OnHand.ShouldBe(20m), i => i.AverageCost.ShouldBe(13m));

            // Counted 18 while the page showed 20: two are missing, whatever is sold meanwhile.
            await stock.CorrectAsync(actor, new PortalCorrection(Guid.CreateVersion7(), branch, item, PortalCorrectionKind.Counted, unit, 18m, 20m, null, null));
            await stock.CorrectAsync(actor, new PortalCorrection(Guid.CreateVersion7(), branch, item, PortalCorrectionKind.TakeOut, unit, 1m, 18m, AdjustmentReason.Damage, null));
            await stock.SetLevelAsync(actor, branch, item, null, 5m);
            (await Should.ThrowAsync<PortalCatalogException>(() => stock.CorrectAsync(actor,
                new PortalCorrection(Guid.CreateVersion7(), branch, item, PortalCorrectionKind.TakeOut, unit, 18m, 17m, AdjustmentReason.Other, null)))).Message.ShouldContain("only 17 in stock");
            return true;
        });

        await SellOneItemAsync(b, item, unit, 3m);
        await SyncAllAsync(a, b);
        await SyncAllAsync(a, b);
        await ShouldAgreeAsync(branch, a, b);
        (await StockOfAsync(a))[item].OnHand.ShouldBe(16m); // 10 + 2 + 10 - 2 - 1 - 3
        foreach (var till in new[] { a, b })
        {
            (await In(till, sp => sp.GetRequiredService<LocalDbContext>().StockBalances.AsNoTracking().SingleAsync(l => l.ProductId == item))).ReorderLevel.Value.ShouldBe(5m);
        }

        // Taken back: the original stays, the tills follow.
        await PortalAsync(tenant, async (sp, actor) =>
        {
            var stock = sp.GetRequiredService<PortalStockHandler>();
            await stock.CancelAsync(actor, delivery);
            (await Should.ThrowAsync<PortalCatalogException>(() => stock.CancelAsync(actor, delivery))).Message.ShouldContain("already cancelled");
            (await stock.DocumentsAsync(actor, branch, null)).Count.ShouldBe(4);
            return true;
        });
        await SyncAllAsync(a, b);
        await ShouldAgreeAsync(branch, a, b);
        (await StockOfAsync(b))[item].OnHand.ShouldBe(6m);
    }

    [Fact]
    public async Task A_waiting_till_hears_about_a_portal_change_at_once()
    {
        var (a, code, ids) = await LinkedBusinessAsync("PC");
        var (item, unit) = await NewStockItemAsync(a, "700001");
        await SyncAllAsync(a);
        var signal = factory.Services.GetRequiredService<StoreChangeSignal>();
        async Task<bool> HeardAsync(Func<IServiceProvider, PortalActor, Task> change, bool stock)
        {
            var start = await signal.WaitAsync(ids.TenantId, ids.BranchId, null, TimeSpan.Zero, default);
            var waiting = signal.WaitAsync(ids.TenantId, ids.BranchId, start.Token, TimeSpan.FromSeconds(10), default);
            await PortalAsync(ids.TenantId, async (sp, actor) =>
            {
                await change(sp, actor);
                return true;
            });
            var heard = await waiting;
            return stock ? heard.Stock : heard.Other;
        }

        // The listener opens its line when the API starts; give it a moment on a busy machine.
        for (var i = 0; i < 50 && await CountAsync("SELECT COUNT(*) FROM pg_stat_activity WHERE query LIKE 'LISTEN tm_portal%' AND @id IS NOT NULL", ids.TenantId) == 0; i++)
        {
            await Task.Delay(200);
        }

        (await HeardAsync((sp, actor) => sp.GetRequiredService<PortalStockHandler>().ReceiveAsync(actor,
            new PortalDelivery(Guid.CreateVersion7(), ids.BranchId, null, null, null, [new PortalReceiveLine("700001", 1m, 10m)])), stock: true)).ShouldBeTrue();
        (await HeardAsync(async (sp, actor) =>
        {
            var catalog = sp.GetRequiredService<PortalCatalogHandler>();
            var p = await catalog.GetAsync(actor, item, null);
            await catalog.SaveAsync(actor, new PortalProductSave(item, p.RowVersion, "New name", null, null, true, new Dictionary<string, decimal?>()));
        }, stock: false)).ShouldBeTrue();
    }

    [Fact]
    public async Task Packs_barcodes_and_the_sku_changed_on_the_portal_follow_on_the_till()
    {
        var (a, _, ids) = await LinkedBusinessAsync("PD");
        var (item, unit) = await NewStockItemAsync(a, "700001");
        var (other, _) = await NewStockItemAsync(a, "700002");
        await SyncAllAsync(a);
        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var catalog = sp.GetRequiredService<PortalCatalogHandler>();
            var p = await catalog.GetAsync(actor, item, null);
            var sack = p.Units.Single(u => u.Code == "SACK").Id;
            var allStores = p.Prices.First(c => c.StoreId is null).PriceListId;
            PortalProductSave Save(string sku, string barcode) => new(item, p.RowVersion, p.Name, p.ReceiptName, null, true,
                new Dictionary<string, decimal?> { [$"{allStores}:{sack}"] = 2300m },
                new PortalProductDetails(sku, p.Details!.TaxCategoryId, false, [new PortalPack(sack, 50m)], [new PortalBarcode(barcode, sack)], p.Details!.BrandId));
            (await Should.ThrowAsync<PortalCatalogException>(() => catalog.SaveAsync(actor, Save("700002", "ABC123")))).Message.ShouldContain("already used by Item 700002");
            await catalog.SaveAsync(actor, Save("700009", "ABC123"));
            var again = await catalog.GetAsync(actor, other, null);
            (await Should.ThrowAsync<PortalCatalogException>(() => catalog.SaveAsync(actor, new PortalProductSave(other, again.RowVersion, again.Name, null, null, true,
                new Dictionary<string, decimal?>(), again.Details! with { Barcodes = [new PortalBarcode("ABC123", unit)] })))).Message.ShouldContain("Barcode ABC123 is already used");

            // The same form again changes nothing.
            var saved = await catalog.GetAsync(actor, item, null);
            await catalog.SaveAsync(actor, new PortalProductSave(item, saved.RowVersion, saved.Name, saved.ReceiptName, null, true, new Dictionary<string, decimal?>(), saved.Details));
            (await catalog.GetAsync(actor, item, null)).RowVersion.ShouldBe(saved.RowVersion);
            return true;
        });
        await SyncAllAsync(a);
        await In(a, async sp =>
        {
            var p = await sp.GetRequiredService<LocalDbContext>().Products.AsNoTracking().SingleAsync(x => x.Id == item);
            p.Sku.ShouldBe("700009");
            p.Barcodes.Single().Code.ShouldBe("ABC123");
            p.Units.Count.ShouldBe(2);
            return true;
        });
    }

    private async Task<Guid> TenantOfAsync(Guid branch)
    {
        await using var db = new Infrastructure.Postgres.Persistence.CloudDbContext(TestSupport.CloudTestDatabase.CloudOptions(factory.ConnectionString));
        return await db.Branches.Where(x => x.Id == branch).Select(x => x.TenantId).SingleAsync();
    }

    [Fact]
    public async Task Customers_and_suppliers_go_both_ways_between_the_portal_and_the_tills()
    {
        var (a, code, ids) = await LinkedBusinessAsync("PF");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);
        var fromTill = await In(a, sp => sp.GetRequiredService<CustomerHandler>().AddAsync(new AddCustomerCommand(null, "Aling Nena", "0917 111", "Purok 1", null, 500m, 15)));
        var supplierFromTill = await In(a, sp => sp.GetRequiredService<SupplierHandler>().AddAsync(new AddSupplierCommand(null,
            new SupplierInput("Juan Trading", "Juan", "0918 222", null, "123-456-789-00000", 30, null))));
        await SyncAllAsync(a, b);

        var (customer, supplier) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var contacts = sp.GetRequiredService<PortalContactsHandler>();
            var mang = new PortalContactDetails("Mang Tomas", null, "0919 333", null, "Pays on Friday", 1500m, 7);
            await contacts.AddAsync(actor, PortalContactKind.Customer, customer, null, mang);
            await contacts.AddAsync(actor, PortalContactKind.Customer, customer, null, mang); // the same form sent twice
            (await Should.ThrowAsync<PortalCatalogException>(() => contacts.AddAsync(actor, PortalContactKind.Customer, Guid.CreateVersion7(), null, mang)))
                .Message.ShouldContain("already exists with the same phone");
            (await Should.ThrowAsync<PortalCatalogException>(() => contacts.AddAsync(actor, PortalContactKind.Customer, Guid.CreateVersion7(), "c0001", mang with { Phone = "1" })))
                .Message.ShouldContain("already used by Aling Nena");
            await Should.ThrowAsync<PortalCatalogException>(() => contacts.AddAsync(actor, PortalContactKind.Customer, Guid.CreateVersion7(), null, mang with { Phone = "1", CreditLimit = -1 }));
            await contacts.AddAsync(actor, PortalContactKind.Supplier, supplier, null, new PortalContactDetails("Feeds Depot", "Liza", null, "Lipa", null, 0, 45));

            var nena = await contacts.GetAsync(actor, PortalContactKind.Customer, fromTill);
            nena.Details.ShouldBe(new PortalContactDetails("Aling Nena", null, "0917 111", "Purok 1", null, 500m, 15));
            await contacts.SaveAsync(actor, PortalContactKind.Customer, fromTill, nena.RowVersion, nena.Details with { CreditLimit = 800m, Status = "Blocked" });
            (await Should.ThrowAsync<PortalCatalogException>(() => contacts.SaveAsync(actor, PortalContactKind.Customer, fromTill, nena.RowVersion, nena.Details)))
                .Message.ShouldContain("changed on a counter");
            var juan = await contacts.GetAsync(actor, PortalContactKind.Supplier, supplierFromTill);
            await contacts.SaveAsync(actor, PortalContactKind.Supplier, supplierFromTill, juan.RowVersion, juan.Details with { TermsDays = 60 });
            var saved = (await contacts.GetAsync(actor, PortalContactKind.Supplier, supplierFromTill)).RowVersion;
            await contacts.SaveAsync(actor, PortalContactKind.Supplier, supplierFromTill, saved, juan.Details with { TermsDays = 60 }); // nothing new: no new version
            (await contacts.GetAsync(actor, PortalContactKind.Supplier, supplierFromTill)).RowVersion.ShouldBe(saved);
            return true;
        });

        await SyncAllAsync(a, b);
        foreach (var till in new[] { a, b })
        {
            await In(till, async sp =>
            {
                var db = sp.GetRequiredService<LocalDbContext>();
                (await db.Customers.AsNoTracking().SingleAsync(c => c.Id == customer)).ShouldSatisfyAllConditions(c => c.Code.ShouldBe("CW0001"), c => c.Name.ShouldBe("Mang Tomas"),
                    c => c.CreditLimit.Amount.ShouldBe(1500m), c => c.TermsDays.ShouldBe(7), c => c.Notes.ShouldBe("Pays on Friday"));
                (await db.Customers.AsNoTracking().SingleAsync(c => c.Id == fromTill)).ShouldSatisfyAllConditions(c => c.CreditLimit.Amount.ShouldBe(800m),
                    c => c.Status.ShouldBe(CustomerStatus.Blocked), c => c.Address.ShouldBe("Purok 1"));
                (await db.Suppliers.AsNoTracking().SingleAsync(x => x.Id == supplier)).ShouldSatisfyAllConditions(x => x.Code.ShouldBe("SW0001"), x => x.ContactPerson.ShouldBe("Liza"));
                (await db.Suppliers.AsNoTracking().SingleAsync(x => x.Id == supplierFromTill)).TermsDays.ShouldBe(60);
                return true;
            });
        }

        // The TIN typed on the first till is still there, and the till's own numbering goes on by itself.
        (await In(a, sp => sp.GetRequiredService<LocalDbContext>().Suppliers.AsNoTracking().SingleAsync(x => x.Id == supplierFromTill))).TinProtected.ShouldNotBeNull();
        var next = await In(b, sp => sp.GetRequiredService<CustomerHandler>().AddAsync(new AddCustomerCommand(null, "Ka Pedring", null, null, null, 0m, null)));
        await In(b, sp => sp.GetRequiredService<CustomerHandler>().UpdateAsync(new UpdateCustomerCommand(customer, "Mang Tomas Cruz", "0919 333", null, null, 1500m, 7, CustomerStatus.Active)));
        await SyncAllAsync(b);
        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var contacts = sp.GetRequiredService<PortalContactsHandler>();
            (await contacts.GetAsync(actor, PortalContactKind.Customer, next)).Code.ShouldBe("C0002");
            (await contacts.GetAsync(actor, PortalContactKind.Customer, customer)).Details.Name.ShouldBe("Mang Tomas Cruz");
            (await contacts.ListAsync(actor, PortalContactKind.Customer, "tomas", 1)).Rows.ShouldHaveSingleItem().Phone.ShouldBe("0919 333");
            return true;
        });
    }

    [Fact]
    public async Task A_branch_added_on_the_portal_gets_its_own_counter_and_its_own_stock()
    {
        var (a, code, ids) = await LinkedBusinessAsync("PG");
        var (item, unit) = await NewStockItemAsync(a, "700001");
        await StockAsync(a, StockDocumentType.Delivery, item, unit, 10m, 5m);
        await SyncAllAsync(a);
        var branch = Guid.CreateVersion7();
        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var branches = sp.GetRequiredService<PortalBranchHandler>();
            var sells = new HashSet<string> { "store", "gadgets" };
            await branches.AddAsync(actor, branch, "b2", "Town branch", "Rizal St.", sells);
            await branches.AddAsync(actor, branch, "b2", "Town branch", "Rizal St.", sells); // the same form sent twice
            (await Should.ThrowAsync<PortalCatalogException>(() => branches.AddAsync(actor, Guid.CreateVersion7(), "B2", "Other", null, sells))).Message.ShouldContain("already used by Town branch");
            (await Should.ThrowAsync<PortalCatalogException>(() => branches.AddAsync(actor, Guid.CreateVersion7(), "B 3", "Other", null, sells))).Message.ShouldContain("Branch code may contain");
            var saved = await branches.GetAsync(actor, branch);
            await branches.SaveAsync(actor, branch, saved.RowVersion, "Town branch 2", saved.Address);
            (await Should.ThrowAsync<PortalCatalogException>(() => branches.SaveAsync(actor, branch, saved.RowVersion, "Late", null))).Message.ShouldContain("while you were editing");
            return true;
        });

        // The first counter knows the branch; a new counter joins it and sells from the branch's own stock.
        await SyncAllAsync(a);
        (await In(a, sp => sp.GetRequiredService<LocalDbContext>().Branches.AsNoTracking().SingleAsync(b => b.Id == branch)))
            .ShouldSatisfyAllConditions(b => b.Code.ShouldBe("B2"), b => b.Name.ShouldBe("Town branch 2"), b => b.Address.ShouldBe("Rizal St."));
        var town = await JoinTillAsync(code, "B2", "tina");
        (await In(town, sp => sp.GetRequiredService<Application.Licensing.StoreModulesHandler>().ActiveAsync())) // what the owner ticked, nobody asked on the counter
            .ShouldSatisfyAllConditions(m => m.Store.ShouldBeTrue(), m => m.Gadgets.ShouldBeTrue(), m => m.AnyFood.ShouldBeFalse());
        await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalStockHandler>().ReceiveAsync(actor,
            new PortalDelivery(Guid.CreateVersion7(), branch, null, null, null, [new PortalReceiveLine("700001", 4m, 6m)])));
        await SyncAllAsync(a, town);
        await SellOneItemAsync(town, item, unit, 1m);
        await SyncAllAsync(town, a);
        (await StockOfAsync(town))[item].OnHand.ShouldBe(3m);
        (await StockOfAsync(a))[item].OnHand.ShouldBe(10m);
        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var stock = sp.GetRequiredService<PortalStockHandler>();
            (await stock.ItemAsync(actor, branch, item, null)).Item.OnHand.ShouldBe(3m);
            (await stock.ItemAsync(actor, ids.BranchId, item, null)).Item.OnHand.ShouldBe(10m);
            return true;
        });

        // An app that renames the branch is heard too.
        await In(a, sp => sp.GetRequiredService<UniversalPOS.Application.Identity.BusinessAdministrationHandler>().UpdateBranchAsync(new(branch, "Town", null)));
        await SyncAllAsync(a);
        (await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalBranchHandler>().GetAsync(actor, branch))).Name.ShouldBe("Town");
    }
}
