using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

[Collection(PortalCollection.Name)]
public sealed class PortalCatalogTests(PortalFactory factory)
{
    private sealed record Shop(Guid TenantId, Guid StoreId, Guid ProductId, Guid UnitId, Guid CategoryId);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private async Task<Shop> SeedAsync()
    {
        await using var scope = factory.Scope();
        var db = scope.ServiceProvider.GetRequiredService<CloudDbContext>();
        var now = DateTimeOffset.UtcNow;
        var code = "P" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var tenant = new Tenant(Guid.CreateVersion7(), code, "Shop " + code, now);
        var branch = new Branch(Guid.CreateVersion7(), tenant.Id, "MAIN", "Main store", null, now);
        db.AddRange(tenant, branch);
        var t = tenant.Id;
        var unit = Guid.CreateVersion7();
        var category = Guid.CreateVersion7();
        var product = Guid.CreateVersion7();
        db.Units.Add(new CloudUnitRecord { Id = unit, TenantId = t, Code = "PC", Name = "Piece", RowVersion = 1 });
        db.Categories.Add(new CloudCategoryRecord { Id = category, TenantId = t, Name = "Drinks", RowVersion = 1 });
        db.Products.Add(new CloudProductRecord { Id = product, TenantId = t, Sku = "000001", Name = "Coke 1L", Type = "NonStock", BaseUnitId = unit, IsActive = true, RowVersion = 3 });
        var defaultList = SeedIds.For(t, "price-list:default");
        db.MasterRecords.AddRange(
            Master(t, "product", product, null, 3, new { id = product, tenantId = t, sku = "000001", name = "Coke 1L", receiptName = "Coke 1L", type = "NonStock",
                baseUnitId = unit, taxCategoryId = Guid.CreateVersion7(), isActive = true, units = new[] { new { unitId = unit, quantityInBase = 1m } }, barcodes = Array.Empty<object>(), rowVersion = 3 }),
            Master(t, "price_list", defaultList, null, 1, new { id = defaultList, tenantId = t, code = "DEFAULT", name = "Default prices", branchId = (Guid?)null }),
            Master(t, "price", Guid.CreateVersion7(), product, 1, new { tenantId = t, priceListId = defaultList, productId = product, unitId = unit, amount = 65m,
                usesDefault = false, effectiveFrom = now.AddDays(-1), createdAt = now.AddDays(-1) }));
        await db.SaveChangesAsync();
        return new Shop(t, branch.Id, product, unit, category);
    }

    private async Task<Guid> SeedProductForAsync(Guid t)
    {
        await using var scope = factory.Scope();
        var db = scope.ServiceProvider.GetRequiredService<CloudDbContext>();
        var now = DateTimeOffset.UtcNow;
        var unit = Guid.CreateVersion7();
        var product = Guid.CreateVersion7();
        var defaultList = SeedIds.For(t, "price-list:default");
        db.Units.Add(new CloudUnitRecord { Id = unit, TenantId = t, Code = "PC", Name = "Piece", RowVersion = 1 });
        db.Products.Add(new CloudProductRecord { Id = product, TenantId = t, Sku = "000001", Name = "Coke 1L", Type = "NonStock", BaseUnitId = unit, IsActive = true, RowVersion = 1 });
        db.MasterRecords.AddRange(
            Master(t, "product", product, null, 1, new { id = product, tenantId = t, sku = "000001", name = "Coke 1L", type = "NonStock", baseUnitId = unit, isActive = true }),
            Master(t, "price", Guid.CreateVersion7(), product, 1, new { tenantId = t, priceListId = defaultList, productId = product, unitId = unit, amount = 65m,
                usesDefault = false, effectiveFrom = now.AddDays(-1), createdAt = now.AddDays(-1) }));
        await db.SaveChangesAsync();
        return product;
    }

    private static CloudMasterRecord Master(Guid tenant, string kind, Guid id, Guid? parent, long version, object payload) => new()
    {
        TenantId = tenant, Kind = kind, Id = id, ParentId = parent, RowVersion = version, Payload = JsonSerializer.Serialize(payload, Web),
        UpdatedAt = DateTimeOffset.UtcNow, Origin = "device",
    };

    [Fact]
    public async Task Owner_edits_a_product_and_prices_and_devices_get_a_new_version()
    {
        var shop = await SeedAsync();
        var other = await SeedAsync();
        await using var scope = factory.Scope();
        var handler = scope.ServiceProvider.GetRequiredService<PortalCatalogHandler>();
        var actor = new PortalActor(Guid.NewGuid(), shop.TenantId);

        var list = await handler.ListAsync(actor, "coke", 1);
        list.Rows.Single().Price.ShouldBe(65m);
        var edit = await handler.GetAsync(actor, shop.ProductId);
        edit.Prices.Count.ShouldBe(2); // all stores + Main store, for the one unit
        var db = scope.ServiceProvider.GetRequiredService<CloudDbContext>();
        var seqBefore = await db.MasterRecords.Where(m => m.TenantId == shop.TenantId && m.Id == shop.ProductId).Select(m => m.Seq).SingleAsync();

        var storeList = SeedIds.For(shop.TenantId, "price-list:branch:" + shop.StoreId.ToString("N"));
        var defaultList = SeedIds.For(shop.TenantId, "price-list:default");
        await handler.SaveAsync(actor, new PortalProductSave(shop.ProductId, 3, "Coca-Cola 1L", null, shop.CategoryId, true, new Dictionary<string, decimal?>
        {
            [$"{defaultList}:{shop.UnitId}"] = 70m,
            [$"{storeList}:{shop.UnitId}"] = 72.50m,
        }));

        var row = await db.MasterRecords.AsNoTracking().SingleAsync(m => m.TenantId == shop.TenantId && m.Kind == "product" && m.Id == shop.ProductId);
        row.RowVersion.ShouldBe(4);
        row.Seq.ShouldBeGreaterThan(seqBefore);
        row.Origin.ShouldBe("portal");
        using (var doc = JsonDocument.Parse(row.Payload))
        {
            doc.RootElement.GetProperty("name").GetString().ShouldBe("Coca-Cola 1L");
            doc.RootElement.GetProperty("categoryId").GetString().ShouldBe(shop.CategoryId.ToString());
        }

        (await db.MasterRecords.CountAsync(m => m.TenantId == shop.TenantId && m.Kind == "price" && m.ParentId == shop.ProductId)).ShouldBe(3);
        (await db.MasterRecords.AnyAsync(m => m.TenantId == shop.TenantId && m.Kind == "price_list" && m.Id == storeList)).ShouldBeTrue();
        (await db.Products.AsNoTracking().SingleAsync(p => p.Id == shop.ProductId)).Name.ShouldBe("Coca-Cola 1L");
        var after = await handler.GetAsync(actor, shop.ProductId);
        after.Prices.Single(p => p.PriceListId == storeList).Amount.ShouldBe(72.50m);
        var audit = scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>();
        (await audit.Audit.AnyAsync(a => a.TenantId == shop.TenantId && a.Action == "product.edited")).ShouldBeTrue();

        // An old form (version 3) is refused, and another business's product can't be opened or saved.
        await Should.ThrowAsync<PortalCatalogException>(() => handler.SaveAsync(actor,
            new PortalProductSave(shop.ProductId, 3, "Stale", null, null, true, new Dictionary<string, decimal?>())));
        await Should.ThrowAsync<PortalNotFoundException>(() => handler.GetAsync(actor, other.ProductId));
        await Should.ThrowAsync<PortalNotFoundException>(() => handler.SaveAsync(actor,
            new PortalProductSave(other.ProductId, 3, "Hijack", null, null, true, new Dictionary<string, decimal?>())));
        await Should.ThrowAsync<PortalCatalogException>(() => handler.SaveAsync(actor,
            new PortalProductSave(shop.ProductId, 4, "Coca-Cola 1L", null, other.CategoryId, true, new Dictionary<string, decimal?>())));
    }

    [Fact]
    public async Task Product_pages_need_sign_in_and_render_for_the_owner()
    {
        var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (await anonymous.GetAsync("/products")).StatusCode.ShouldBe(HttpStatusCode.Redirect);

        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await client.GetStringAsync("/login");
        await PortalSetupTests.PostAsync(client, "/login", login, new() { ["Input.Email"] = email, ["Input.Password"] = "temporary password 1" });
        var codePage = await client.GetStringAsync("/login/code");
        await PortalSetupTests.PostAsync(client, "/login/code", codePage, new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(factory, email) });

        (await client.GetAsync("/products?q=x")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // A product of the owner's own business renders with its price boxes.
        Guid tenantId;
        await using (var scope = factory.Scope())
        {
            tenantId = await scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>().Users.Where(u => u.Email == email)
                .Select(u => u.TenantId).SingleAsync();
        }

        var product = await SeedProductForAsync(tenantId);
        var page = await client.GetStringAsync($"/products/{product}");
        page.ShouldContain("Coke 1L");
        page.ShouldContain("All stores");
        var list = await client.GetStringAsync("/products");
        list.ShouldContain("65.00 / PC"); // Blazor encodes the peso sign
        (await client.GetStringAsync($"/products/{Guid.NewGuid()}")).ShouldContain("Product not found");
    }
}
