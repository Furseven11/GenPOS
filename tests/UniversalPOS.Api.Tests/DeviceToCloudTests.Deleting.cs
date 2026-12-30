using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>The owner deletes on the portal and real devices follow, also one that was offline (docs/SPRINT-28.md).</summary>
public sealed partial class DeviceToCloudTests
{
    private Task DeleteAsync(Guid tenant, PortalDeleteKind kind, Guid id, bool completely) => PortalAsync(tenant, async (sp, actor) =>
    {
        var handler = sp.GetRequiredService<PortalDeletionHandler>();
        var preview = await handler.PreviewAsync(actor, kind, id);
        preview.Completely.ShouldBe(completely);
        await handler.DeleteAsync(actor, kind, id, preview.RowVersion, completely);
        return true;
    });

    private static Task<T> LocalAsync<T>(ServiceProvider till, Func<LocalDbContext, Task<T>> read) => In(till, sp => read(sp.GetRequiredService<LocalDbContext>()));

    private static Task<Guid> SaveCategoryAsync(ServiceProvider till, string name, Guid? parent = null) =>
        In(till, sp => sp.GetRequiredService<CatalogSetupHandler>().SaveCategoryAsync(new SaveCategoryCommand(null, name, parent)));

    [Fact]
    public async Task A_product_nobody_used_goes_from_every_till_and_its_sku_is_free_again()
    {
        var (a, code, ids) = await LinkedBusinessAsync("DA");
        var (item, _) = await NewStockItemAsync(a, "700001");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);
        (await LocalAsync(b, db => db.Products.AnyAsync(p => p.Id == item))).ShouldBeTrue();

        await DeleteAsync(ids.TenantId, PortalDeleteKind.Product, item, completely: true);
        await SyncAllAsync(a, b);
        foreach (var till in new[] { a, b })
        {
            (await LocalAsync(till, db => db.Products.AnyAsync(p => p.Id == item))).ShouldBeFalse();
            (await LocalAsync(till, db => db.ProductPrices.AnyAsync(p => p.ProductId == item))).ShouldBeFalse();
        }

        (await CountAsync("SELECT COUNT(*) FROM reporting.products WHERE id = @id", item)).ShouldBe(0);
        (await CountAsync("SELECT COUNT(*) FROM sync.master_records WHERE parent_id = @id", item)).ShouldBe(0);

        // The number can be given again, and a till that joins later never hears of the old one.
        var (again, _) = await NewStockItemAsync(a, "700001");
        await SyncAllAsync(a, b);
        (await LocalAsync(b, db => db.Products.AnyAsync(p => p.Id == again))).ShouldBeTrue();
        var c = await JoinTillAsync(code, "MAIN", "carla");
        await SyncAllAsync(c);
        (await LocalAsync(c, db => db.Products.Where(p => p.Id == again || p.Id == item).Select(p => p.Id).ToListAsync())).ShouldBe([again]);
        (await In(c, sp => sp.GetRequiredService<Application.Abstractions.Persistence.IAppSettingsRepository>().GetAsync(Application.Abstractions.Persistence.AppSettingKeys.SyncPullProblems)) ?? string.Empty).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_offline_till_that_sold_a_deleted_product_keeps_its_sale_and_every_till_agrees_on_the_stock()
    {
        var (a, code, ids) = await LinkedBusinessAsync("DB");
        var (item, unit) = await NewStockItemAsync(a, "700001");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);
        await DeleteAsync(ids.TenantId, PortalDeleteKind.Product, item, completely: true);
        await SyncAllAsync(a);
        (await LocalAsync(a, db => db.Products.AnyAsync(p => p.Id == item))).ShouldBeFalse();

        // Till b did not hear of it yet, and sells one.
        await SellOneItemAsync(b, item, unit, 1m);
        await SyncAllAsync(b, a, b);
        await SyncAllAsync(a, b);
        foreach (var till in new[] { a, b })
        {
            (await LocalAsync(till, db => db.Products.AsNoTracking().SingleAsync(p => p.Id == item))).IsActive.ShouldBeFalse();
        }

        await ShouldAgreeAsync(ids.BranchId, a, b);
        (await CountAsync("SELECT COUNT(*) FROM reporting.sale_lines WHERE product_id = @id", item)).ShouldBe(1);
        (await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalCatalogHandler>().ListAsync(actor, new PortalItemFilter(), 1))).Rows
            .ShouldNotContain(r => r.Id == item);
        await PortalAsync(ids.TenantId, (sp, actor) => Should.ThrowAsync<PortalNotFoundException>(() => sp.GetRequiredService<PortalCatalogHandler>().GetAsync(actor, item, null)));
    }

    [Fact]
    public async Task A_product_with_stock_leaves_the_lists_and_a_till_that_edits_it_does_not_bring_it_back()
    {
        var (a, b, item, unit, branch) = await TwoTillsAsync("DC", 10m);
        var tenant = await TenantOfAsync(branch);
        await PortalAsync(tenant, async (sp, actor) =>
        {
            var p = await sp.GetRequiredService<PortalDeletionHandler>().PreviewAsync(actor, PortalDeleteKind.Product, item);
            p.OnHand.ShouldBe(10m);
            // Told "completely" by an old page: refused, and nothing is deleted.
            (await Should.ThrowAsync<PortalCatalogException>(() => sp.GetRequiredService<PortalDeletionHandler>().DeleteAsync(actor, PortalDeleteKind.Product, item, p.RowVersion, true)))
                .Message.ShouldContain("Read what will happen now");
            return true;
        });
        await DeleteAsync(tenant, PortalDeleteKind.Product, item, completely: false);

        // Till b is offline, switches it off and on (a higher version than the cloud's) and receives more of it.
        for (var i = 0; i < 3; i++)
        {
            await In(b, sp => sp.GetRequiredService<ProductManagementHandler>().SetActiveAsync(new SetProductActiveCommand(item, i % 2 == 0)));
        }

        await StockAsync(b, StockDocumentType.Delivery, item, unit, 5m, 10m);
        await SyncAllAsync(b, a, b);
        await SyncAllAsync(a, b);
        foreach (var till in new[] { a, b })
        {
            (await LocalAsync(till, db => db.Products.AsNoTracking().SingleAsync(p => p.Id == item))).IsActive.ShouldBeFalse();
        }

        await ShouldAgreeAsync(branch, a, b);
        await PortalAsync(tenant, async (sp, actor) =>
        {
            (await sp.GetRequiredService<PortalCatalogHandler>().ListAsync(actor, new PortalItemFilter(), 1)).Rows.ShouldNotContain(r => r.Id == item);
            await Should.ThrowAsync<PortalNotFoundException>(() => sp.GetRequiredService<PortalDeletionHandler>().PreviewAsync(actor, PortalDeleteKind.Product, item));
            return true;
        });
        (await CountAsync("SELECT COUNT(*) FROM reporting.products WHERE id = @id AND deleted_at IS NOT NULL", item)).ShouldBe(1);
    }

    [Fact]
    public async Task Deleting_a_category_and_a_brand_leaves_their_products_and_sub_categories()
    {
        var (a, code, ids) = await LinkedBusinessAsync("DD");
        var drinks = await SaveCategoryAsync(a, "My drinks");
        var cola = await SaveCategoryAsync(a, "My cola", drinks);
        var brand = await In(a, sp => sp.GetRequiredService<CatalogSetupHandler>().SaveBrandAsync(new SaveBrandCommand(null, "My brand")));
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);
        var item = Guid.CreateVersion7();
        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalNewProductHandler>();
            var form = await handler.FormAsync(actor);
            form.Brands.ShouldContain(x => x.Id == brand);
            await handler.CreateAsync(actor, new PortalProductNew(item, form.Sku, "Cola 1L", null, ProductType.Stock, form.Units[0].Id, form.Taxes[0].Id, drinks, null, null, false, null,
                60m, new Dictionary<Guid, decimal>(), [], [], brand));
            return true;
        });
        await SyncAllAsync(a, b);
        (await LocalAsync(b, db => db.Products.AsNoTracking().SingleAsync(p => p.Id == item))).ShouldSatisfyAllConditions(p => p.CategoryId.ShouldBe(drinks), p => p.BrandId.ShouldBe(brand));

        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalDeletionHandler>();
            (await handler.PreviewAsync(actor, PortalDeleteKind.Category, drinks)).ShouldSatisfyAllConditions(p => p.Products.ShouldBe(1), p => p.Children.ShouldBe(1));
            (await handler.PreviewAsync(actor, PortalDeleteKind.Brand, brand)).Products.ShouldBe(1);
            return true;
        });
        await DeleteAsync(ids.TenantId, PortalDeleteKind.Category, drinks, completely: true);
        await DeleteAsync(ids.TenantId, PortalDeleteKind.Brand, brand, completely: true);

        // Meanwhile an offline till still puts a sub-category under it.
        var late = await SaveCategoryAsync(b, "Late one", drinks);
        await SyncAllAsync(b, a);
        await SyncAllAsync(b, a);
        foreach (var till in new[] { a, b })
        {
            (await LocalAsync(till, db => db.Products.AsNoTracking().SingleAsync(p => p.Id == item))).ShouldSatisfyAllConditions(p => p.CategoryId.ShouldBeNull(), p => p.BrandId.ShouldBeNull(),
                p => p.IsActive.ShouldBeTrue());
            (await LocalAsync(till, db => db.Categories.AsNoTracking().SingleAsync(c => c.Id == cola))).ParentId.ShouldBeNull();
            (await LocalAsync(till, db => db.Categories.AsNoTracking().SingleAsync(c => c.Id == late))).ParentId.ShouldBeNull();
            (await LocalAsync(till, db => db.Brands.AnyAsync(x => x.Id == brand))).ShouldBeFalse();
        }

        (await LocalAsync(a, db => db.Categories.AnyAsync(c => c.Id == drinks))).ShouldBeFalse();
        (await LocalAsync(b, db => db.Categories.Where(c => c.Id == drinks).Select(c => c.IsActive).ToListAsync())).ShouldNotContain(true);
    }

    [Fact]
    public async Task A_deleted_customer_who_owes_an_offline_till_shows_again_in_the_utang_report()
    {
        var (a, code, ids) = await LinkedBusinessAsync("DE");
        var (item, unit) = await NewStockItemAsync(a, "700001");
        var customer = await In(a, sp => sp.GetRequiredService<CustomerHandler>().AddAsync(new AddCustomerCommand(null, "Aling Nena", "0917 111", "Purok 1", null, 500m, 15)));
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);
        await DeleteAsync(ids.TenantId, PortalDeleteKind.Customer, customer, completely: true);
        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE aggregate_id = @id AND payload::text LIKE '%Purok%'", customer)).ShouldBe(0);
        (await CountAsync("SELECT COUNT(*) FROM sync.master_records WHERE id = @id AND payload::text LIKE '%Purok%'", customer)).ShouldBe(0);
        await SyncAllAsync(a);
        (await LocalAsync(a, db => db.Customers.AnyAsync(c => c.Id == customer))).ShouldBeFalse();

        await In(b, sp => sp.GetRequiredService<CustomerPaymentHandler>().AdjustAsync(new AdjustBalanceCommand(customer, 120m, "Old balance")));
        await SyncAllAsync(b, a, b);
        (await LocalAsync(b, db => db.Customers.AsNoTracking().SingleAsync(c => c.Id == customer))).ShouldSatisfyAllConditions(c => c.Status.ShouldBe(CustomerStatus.Inactive),
            c => c.Phone.ShouldBe("0917 111"));
        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            (await sp.GetRequiredService<PortalContactsHandler>().ListAsync(actor, PortalContactKind.Customer, null, 1)).Rows.ShouldBeEmpty();
            var (parties, lines) = await sp.GetRequiredService<Application.Abstractions.Portal.IPortalReportQueries>().LedgerAsync(actor.TenantId, "customer", null);
            PortalReportsHandler.Age(parties, lines, DateOnly.FromDateTime(DateTime.UtcNow)).ShouldHaveSingleItem().ShouldSatisfyAllConditions(x => x.Name.ShouldBe("Aling Nena"),
                x => x.Balance.ShouldBe(120m));
            return true;
        });

        // The code is not given to somebody else.
        await PortalAsync(ids.TenantId, (sp, actor) => Should.ThrowAsync<PortalCatalogException>(() => sp.GetRequiredService<PortalContactsHandler>().AddAsync(actor,
            PortalContactKind.Customer, Guid.CreateVersion7(), "C0001", new PortalContactDetails("New one", null, null, null, null, 0, null))));
    }
}
