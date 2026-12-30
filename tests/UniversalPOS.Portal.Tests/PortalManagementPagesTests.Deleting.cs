using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Portal;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Portal.Tests;

/// <summary>Categories, brands and deleting through the real pages (docs/SPRINT-28.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    [GeneratedRegex("name=\"version\" value=\"([^\"]+)\"")]
    private static partial Regex FormVersion();

    private static async Task<Guid> AddGroupAsync(Business b, string kind, string name, Guid? parent = null)
    {
        var page = await b.Client.GetStringAsync($"/{kind}/new");
        var id = Guid.Parse(FormId().Match(page).Groups[1].Value);
        var added = await PostAsync(b.Client, $"/{kind}/new", page, new() { ["_handler"] = "group", ["id"] = id.ToString(), ["name"] = name, ["parent"] = parent?.ToString() ?? string.Empty });
        added.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        added.Headers.Location!.ToString().ShouldEndWith($"{kind}/{id}?added=1");
        return id;
    }

    private static async Task<Guid> AddProductAsync(Business b, string sku, string name, Dictionary<string, string>? more = null)
    {
        var page = await b.Client.GetStringAsync("/products/new?service=store");
        var id = Guid.Parse(FormId().Match(page).Groups[1].Value);
        var fields = new Dictionary<string, string>(more ?? [])
        {
            ["_handler"] = "newproduct", ["id"] = id.ToString(), ["sku"] = sku, ["name"] = name, ["type"] = "Stock", ["unit"] = SeedIds.For(b.Tenant, "unit:PC").ToString(),
            ["tax"] = SeedIds.For(b.Tenant, "tax:VAT").ToString(), ["price"] = "25",
        };
        var added = await PostAsync(b.Client, "/products/new?service=store", page, fields);
        added.StatusCode.ShouldBe(HttpStatusCode.Redirect, Regex.Match(await added.Content.ReadAsStringAsync(), "role=\"alert\">([^<]*)").Groups[1].Value);
        return id;
    }

    private static async Task<HttpResponseMessage> DeleteAsync(Business b, string path, string page, bool completely) => await PostAsync(b.Client, path, page, new()
    {
        ["_handler"] = "delete", ["version"] = FormVersion().Match(page).Groups[1].Value, ["completely"] = completely ? "true" : "false",
    });

    [Fact]
    public async Task Owner_adds_renames_and_deletes_categories_and_brands()
    {
        var b = await SignedInAsync();
        var home = Text(await b.Client.GetStringAsync("/products"));
        home.ShouldContain("href=\"categories\"");
        home.ShouldContain("href=\"brands\"");
        var drinks = await AddGroupAsync(b, "categories", "Drinks");
        var cola = await AddGroupAsync(b, "categories", "Cola", drinks);
        var brand = await AddGroupAsync(b, "brands", "San Miguel");
        await AddGroupAsync(b, "categories", "Canned goods");

        // The same name twice in one place is refused, and what was typed stays.
        var page = await b.Client.GetStringAsync("/categories/new");
        var refused = Text(await (await PostAsync(b.Client, "/categories/new", page, new() { ["_handler"] = "group", ["id"] = Guid.CreateVersion7().ToString(), ["name"] = "drinks" }))
            .Content.ReadAsStringAsync());
        refused.ShouldContain("There is already a category called drinks.");
        refused.ShouldContain("value=\"drinks\"");

        // Added to a product, one chosen and one typed.
        var item = await AddProductAsync(b, "000001", "Coke 1L", new() { ["category"] = cola.ToString(), ["newBrand"] = "Coca-Cola" });
        var edit = Text(await b.Client.GetStringAsync($"/products/{item}"));
        edit.ShouldMatch("selected[^>]*>Coca-Cola<|<option[^>]*selected[^>]*>Coca-Cola");
        await SaveAsync("product-edit-delete", edit);
        await SaveAsync("product-new-brand", await b.Client.GetStringAsync("/products/new?service=store"));

        var list = Text(await b.Client.GetStringAsync("/categories"));
        list.ShouldMatch($"data-under=\"{drinks}\">\\s*<td class=\"step-1\">\\s*<a class=\"row-link\"[^>]*>Cola");
        await SaveAsync("categories", list);
        await SaveAsync("category", await b.Client.GetStringAsync($"/categories/{cola}"));
        var used = Text(await b.Client.GetStringAsync("/categories?show=used"));
        used.ShouldContain("Cola");
        used.ShouldNotContain("Canned goods");
        await SaveAsync("brands", await b.Client.GetStringAsync("/brands"));

        // Renamed; an old page is refused.
        page = await b.Client.GetStringAsync($"/brands/{brand}");
        var fields = new Dictionary<string, string> { ["_handler"] = "group", ["version"] = "1", ["name"] = "San Miguel Corp", ["active"] = "true" };
        (await PostAsync(b.Client, $"/brands/{brand}", page, fields)).Headers.Location!.ToString().ShouldEndWith("?saved=1");
        Text(await (await PostAsync(b.Client, $"/brands/{brand}", page, new(fields) { ["name"] = "Late" })).Content.ReadAsStringAsync()).ShouldContain("while you were editing");
        Text(await b.Client.GetStringAsync("/brands")).ShouldContain("San Miguel Corp");

        // Deleted: the product stays, without it.
        page = Text(await b.Client.GetStringAsync($"/categories/{cola}/delete"));
        page.ShouldContain("will be deleted completely.");
        page.ShouldContain("1 product will have no category.");
        await SaveAsync("delete-category", page);
        (await DeleteAsync(b, $"/categories/{cola}/delete", page, true)).Headers.Location!.ToString().ShouldEndWith("categories?deleted=1");
        list = Text(await b.Client.GetStringAsync("/categories?deleted=1"));
        list.ShouldContain("Deleted.");
        list.ShouldNotContain(">Cola<");
        Listed(Text(await b.Client.GetStringAsync("/products?category=none"))).ShouldBe(["Coke 1L"]);
        Text(await b.Client.GetStringAsync($"/categories/{cola}")).ShouldContain("Category not found");

        static List<string> Listed(string html) => Regex.Matches(html, "class=\"row-link\"[^>]*>([^<]+)<").Select(m => m.Groups[1].Value).ToList();
    }

    [Fact]
    public async Task The_delete_page_says_what_will_happen_and_does_that()
    {
        var b = await SignedInAsync();
        var unused = await AddProductAsync(b, "000001", "Never sold", new() { ["barcode"] = "NS-ONE-1" });
        var used = await AddProductAsync(b, "000002", "Has stock", new() { [$"open.{b.Main}"] = "12", [$"cost.{b.Main}"] = "20", ["barcode"] = "HS-TWO-2" });
        var page = Text(await b.Client.GetStringAsync($"/products/{unused}/delete"));
        page.ShouldContain("will be deleted completely.");
        page.ShouldContain("Delete completely</button>");
        await SaveAsync("delete-unused", page);
        var other = Text(await b.Client.GetStringAsync($"/products/{used}/delete"));
        other.ShouldContain("the old records stay");
        other.ShouldContain("12 still on hand.");
        await SaveAsync("delete-used", other);

        // Used after the page was opened: asked again instead of deleted.
        Text(await (await DeleteAsync(b, $"/products/{used}/delete", other, true)).Content.ReadAsStringAsync()).ShouldContain("Read what will happen now");

        (await DeleteAsync(b, $"/products/{unused}/delete", page, true)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await DeleteAsync(b, $"/products/{used}/delete", other, false)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var list = Text(await b.Client.GetStringAsync("/products"));
        list.ShouldNotContain("Never sold");
        list.ShouldNotContain("Has stock");
        Text(await b.Client.GetStringAsync($"/stock?store={b.Main}")).ShouldNotContain("Has stock");
        Text(await b.Client.GetStringAsync("/stock/receive")).ShouldNotContain("Has stock");
        Text(await b.Client.GetStringAsync($"/products/{used}")).ShouldContain("Product not found");
        Text(await b.Client.GetStringAsync("/stock/changes")).ShouldContain("WEB-000001"); // its record stays

        // The erased one's number and barcodes are free, of the other only the barcodes.
        await AddProductAsync(b, "000001", "New one", new() { ["barcode"] = "NS-ONE-1" });
        await AddProductAsync(b, "000003", "New two", new() { ["barcode"] = "HS-TWO-2" });
        await using var scope = factory.Scope(b.Tenant);
        var add = scope.ServiceProvider.GetRequiredService<PortalNewProductHandler>();
        var actor = new PortalActor(Guid.CreateVersion7(), b.Tenant);
        var form = await add.FormAsync(actor);
        form.Sku.ShouldBe("000004");
        (await Should.ThrowAsync<PortalCatalogException>(() => add.CreateAsync(actor, new PortalProductNew(Guid.CreateVersion7(), "000002", "Clash", null,
            Domain.Catalog.ProductType.Stock, form.Units[0].Id, form.Taxes[0].Id, null, null, null, false, null, 1m, new Dictionary<Guid, decimal>(), [], []))))
            .Message.ShouldContain("belongs to a product you deleted");

        await using var db = factory.OpenAll();
        (await db.Products.IgnoreQueryFilters().Where(p => p.TenantId == b.Tenant).Select(p => p.Id).ToListAsync()).ShouldSatisfyAllConditions(
            x => x.ShouldContain(used), x => x.ShouldNotContain(unused));
        (await db.StockBalances.SingleAsync(x => x.TenantId == b.Tenant && x.ProductId == used)).OnHand.ShouldBe(12m);
        (await db.MasterRecords.CountAsync(m => m.TenantId == b.Tenant && m.ParentId == unused)).ShouldBe(0);
        (await db.MasterRecords.CountAsync(m => m.TenantId == b.Tenant && m.ParentId == used)).ShouldBe(1);
    }

    [Fact]
    public async Task Customers_and_suppliers_are_deleted_and_another_business_can_not_do_it()
    {
        var mine = await SignedInAsync();
        var other = await SignedInAsync();
        var actor = new PortalActor(Guid.CreateVersion7(), mine.Tenant);
        var (owes, clean, supplier) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await using var scope = factory.Scope(mine.Tenant);
        var contacts = scope.ServiceProvider.GetRequiredService<PortalContactsHandler>();
        await contacts.AddAsync(actor, PortalContactKind.Customer, owes, null, new("Aling Nena", null, "0917 1", null, null, 500, 15));
        await contacts.AddAsync(actor, PortalContactKind.Customer, clean, null, new("Mang Tomas", null, "0917 2", "Purok 9", null, 0, null));
        await contacts.AddAsync(actor, PortalContactKind.Supplier, supplier, null, new("Feed Depot", null, null, null, null, 0, null));
        await using (var db = factory.OpenAll())
        {
            db.CustomerLedger.Add(new CloudCustomerLedgerRecord { Id = Guid.CreateVersion7(), TenantId = mine.Tenant, BranchId = mine.Main, CustomerId = owes, Type = "Charge", Amount = 350m, OccurredAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        // Not somebody else's.
        Text(await other.Client.GetStringAsync($"/customers/{clean}/delete")).ShouldContain("Customer not found");
        await using (var theirs = factory.Scope(other.Tenant))
        {
            await Should.ThrowAsync<PortalNotFoundException>(() => theirs.ServiceProvider.GetRequiredService<PortalDeletionHandler>()
                .DeleteAsync(new(Guid.CreateVersion7(), other.Tenant), PortalDeleteKind.Customer, clean, 1, true));
        }

        var page = Text(await mine.Client.GetStringAsync($"/customers/{owes}/delete"));
        page.ShouldContain("Still owes you ₱350.00.");
        await SaveAsync("delete-customer", page);
        (await DeleteAsync(mine, $"/customers/{owes}/delete", page, false)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        page = Text(await mine.Client.GetStringAsync($"/customers/{clean}/delete"));
        (await DeleteAsync(mine, $"/customers/{clean}/delete", page, true)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        page = Text(await mine.Client.GetStringAsync($"/suppliers/{supplier}/delete"));
        (await DeleteAsync(mine, $"/suppliers/{supplier}/delete", page, true)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var list = Text(await mine.Client.GetStringAsync("/customers"));
        list.ShouldNotContain("Aling Nena");
        list.ShouldNotContain("Mang Tomas");
        Text(await mine.Client.GetStringAsync("/suppliers")).ShouldNotContain("Feed Depot");
        Text(await mine.Client.GetStringAsync("/reports?tab=utang")).ShouldContain("Aling Nena"); // still to be collected

        await using var all = factory.OpenAll();
        (await all.MasterRecords.Where(m => m.TenantId == mine.Tenant && m.Id == clean).Select(m => m.Payload).SingleAsync()).ShouldNotContain("Purok 9");
        (await all.Customers.CountAsync(c => c.Id == clean)).ShouldBe(0);
    }
}
