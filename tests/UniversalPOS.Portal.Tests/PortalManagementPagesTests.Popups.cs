using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>The category form with its sub-categories and products, and what the pop-ups read from the pages (docs/SPRINT-33.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    [GeneratedRegex("name=\"sub\\.([0-9a-f-]{36})\"[^>]*data-sub-new")]
    private static partial Regex NewSub();

    [GeneratedRegex("data-new-ids=\"([^\"]*)\"")]
    private static partial Regex NewIds();

    [Fact]
    public async Task A_category_is_saved_with_its_sub_categories_and_products_in_one_step()
    {
        var b = await SignedInAsync();
        var coke = await AddProductAsync(b, "000001", "Coke 1L");
        var juice = await AddProductAsync(b, "000002", "Zest-O orange");
        var ice = await AddProductAsync(b, "000003", "Tube ice");
        var taken = await AddProductAsync(b, "000004", "Sardines", new() { ["newCategory"] = "Canned goods" });
        Text(await b.Client.GetStringAsync("/categories")).ShouldContain("3 products</a> have no category yet.");

        // The form offers only products without a category, and ids for what is typed in it.
        var page = Text(await b.Client.GetStringAsync("/categories/new"));
        page.ShouldContain("Zest-O orange");
        page.ShouldNotContain("Sardines");
        page.ShouldContain("data-title=\"Add category\"");
        Text(await b.Client.GetStringAsync("/categories/new?find=zest")).ShouldSatisfyAllConditions(x => x.ShouldContain("Zest-O orange"), x => x.ShouldNotContain("Coke 1L"));
        var drinks = Guid.Parse(FormId().Match(page).Groups[1].Value);
        var soft = Guid.Parse(NewSub().Match(page).Groups[1].Value);
        var juices = Guid.Parse(NewIds().Match(page).Groups[1].Value.Split(' ')[0]);
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "group", ["id"] = drinks.ToString(), ["name"] = "Drinks", [$"sub.{soft}"] = "Soft drinks", [$"sub.{juices}"] = "soft DRINKS",
            [$"put.{soft}"] = coke.ToString(), [$"put.{juices}"] = juice.ToString(), [$"put.{drinks}"] = ice.ToString(),
        };

        // Refused as a whole; nothing typed or chosen is lost, and nothing is saved.
        var refused = Text(await (await PostAsync(b.Client, "/categories/new", page, fields)).Content.ReadAsStringAsync());
        refused.ShouldContain("There is already a category called soft DRINKS there.");
        refused.ShouldContain($"name=\"sub.{soft}\" value=\"Soft drinks\"");
        refused.ShouldContain($"name=\"put.{soft}\" value=\"{coke}\"");
        Text(await b.Client.GetStringAsync("/categories")).ShouldNotContain(">Drinks</a>");

        fields[$"sub.{juices}"] = "Juice";
        long before;
        await using (var db = factory.OpenAll())
        {
            before = (await db.MasterRecords.SingleAsync(m => m.TenantId == b.Tenant && m.Kind == "product" && m.Id == coke)).RowVersion;
        }

        var added = await PostAsync(b.Client, "/categories/new", page, fields);
        added.Headers.Location!.ToString().ShouldEndWith($"categories/{drinks}?added=1&subs=2&products=3");
        Text(await b.Client.GetStringAsync(added.Headers.Location!)).ShouldContain("Drinks is added, with 2 sub-categories and 3 products.");
        (await PostAsync(b.Client, "/categories/new", page, fields)).StatusCode.ShouldBe(HttpStatusCode.Redirect); // sent twice: once saved
        await using (var db = factory.OpenAll())
        {
            (await db.Products.Where(p => p.TenantId == b.Tenant).ToDictionaryAsync(p => p.Id, p => p.CategoryId)).ShouldSatisfyAllConditions(
                x => x[coke].ShouldBe(soft), x => x[juice].ShouldBe(juices), x => x[ice].ShouldBe(drinks), x => x[taken].ShouldNotBeNull());
            var sent = await db.MasterRecords.SingleAsync(m => m.TenantId == b.Tenant && m.Kind == "product" && m.Id == coke);
            sent.RowVersion.ShouldBe(before + 1); // the counters download it
            sent.Payload.ShouldContain(soft.ToString());
            (await db.MasterRecords.CountAsync(m => m.TenantId == b.Tenant && m.Kind == "category")).ShouldBe(4);
        }

        // Under its category in the list; with a search its path is written out.
        var list = Text(await b.Client.GetStringAsync("/categories"));
        list.ShouldMatch($"data-row=\"{soft}\" data-under=\"{drinks}\">\\s*<td class=\"step-1\">");
        list.ShouldNotContain("no category yet");
        Text(await b.Client.GetStringAsync("/categories?q=soft")).ShouldContain("Drinks › </span>");

        // Later: one more sub-category, without changing the category itself; and a product that got a category meanwhile is refused.
        page = Text(await b.Client.GetStringAsync($"/categories/{drinks}"));
        page.ShouldContain("1 product, and 2 products in its sub-categories.");
        page.ShouldContain($"data-sub=\"{soft}\" data-had=\"1\"");
        var water = Guid.Parse(NewSub().Match(page).Groups[1].Value);
        fields = new() { ["_handler"] = "group", ["version"] = "1", ["name"] = "Drinks", ["active"] = "true", [$"sub.{water}"] = "Water", [$"put.{water}"] = taken.ToString() };
        Text(await (await PostAsync(b.Client, $"/categories/{drinks}", page, fields)).Content.ReadAsStringAsync()).ShouldContain("Sardines got another category meanwhile.");
        fields.Remove($"put.{water}");
        (await PostAsync(b.Client, $"/categories/{drinks}", page, fields)).Headers.Location!.ToString().ShouldEndWith("?saved=1&subs=1");
        Text(await b.Client.GetStringAsync("/categories")).ShouldContain(">Water</a>");

        // Three levels at most, so a third-level category has no place for more.
        var third = await AddGroupAsync(b, "categories", "Mineral", water);
        (await b.Client.GetStringAsync($"/categories/{third}")).ShouldNotContain("data-sub-new");
        (await b.Client.GetStringAsync("/brands/new")).ShouldNotContain("data-sub-new");
    }

    [Fact]
    public async Task Products_go_only_into_categories_of_this_form_and_of_this_business()
    {
        var mine = await SignedInAsync();
        var other = await SignedInAsync();
        var product = await AddProductAsync(mine, "000001", "Coke 1L");
        var theirs = await AddProductAsync(other, "000001", "Theirs");
        var feeds = await AddGroupAsync(mine, "categories", "Feeds");
        var drinks = await AddGroupAsync(mine, "categories", "Drinks");
        await using var scope = factory.Scope(mine.Tenant);
        var handler = scope.ServiceProvider.GetRequiredService<PortalGroupsHandler>();
        var actor = new PortalActor(Guid.CreateVersion7(), mine.Tenant);
        PortalGroupMore Put(Guid target, params Guid[] products) => new([], new Dictionary<Guid, IReadOnlyCollection<Guid>> { [target] = products });
        Task Save(PortalGroupMore more) => handler.SaveAsync(actor, PortalGroupKind.Category, drinks, 1, "Drinks", null, true, more);

        (await Should.ThrowAsync<PortalCatalogException>(() => Save(Put(feeds, product)))).Message.ShouldContain("not there any more");
        (await Should.ThrowAsync<PortalCatalogException>(() => Save(Put(drinks, theirs)))).Message.ShouldContain("deleted or chosen twice");
        (await Should.ThrowAsync<PortalCatalogException>(() => Save(Put(drinks, product, product)))).Message.ShouldContain("deleted or chosen twice");
        (await Should.ThrowAsync<PortalCatalogException>(() => Save(new([new(feeds, "Feeds")], new Dictionary<Guid, IReadOnlyCollection<Guid>>())))).Message.ShouldContain("Open the page again");
        (await Should.ThrowAsync<PortalCatalogException>(() => Save(new(Enumerable.Range(0, 21).Select(n => new PortalNamed(Guid.CreateVersion7(), "S" + n)).ToList(),
            new Dictionary<Guid, IReadOnlyCollection<Guid>>())))).Message.ShouldContain("too much for one save");
        (await handler.PickAsync(actor, "coke")).Total.ShouldBe(1);
        await Save(Put(drinks, product));
        (await handler.PickAsync(actor, null)).Total.ShouldBe(0);
        (await handler.ListAsync(actor, PortalGroupKind.Category, null, false, 1)).Rows.Single(r => r.Id == drinks).Products.ShouldBe(1);
    }

    /// <summary>js/popup.js needs these marks: a title, a form, the way out, and the words after saving.</summary>
    [Fact]
    public async Task Every_short_form_can_be_shown_as_a_pop_up()
    {
        var b = await SignedInAsync();
        var item = await AddProductAsync(b, "000001", "Coke 1L", new() { [$"open.{b.Main}"] = "12", [$"cost.{b.Main}"] = "20" });
        var category = await AddGroupAsync(b, "categories", "Drinks");
        foreach (var path in new[] { "/categories/new", $"/categories/{category}", $"/categories/{category}/delete", "/brands/new", "/customers/new", "/suppliers/new", "/stores/new", $"/stock/{b.Main}/{item}" })
        {
            var html = await b.Client.GetStringAsync(path);
            html.ShouldContain("<template data-popup-head data-title=\"", customMessage: path);
            html.ShouldContain("data-popup-part", customMessage: path);
            html.ShouldContain("data-popup-cancel", customMessage: path);
        }

        foreach (var path in new[] { "/categories", "/stock?store=" + b.Main })
        {
            (await b.Client.GetStringAsync(path)).ShouldMatch("<tr data-row=\"[0-9a-f-]{36}\"[\\s\\S]*?class=\"row-link\"[^>]*data-popup-link", customMessage: path);
        }

        // The owner's rule: no "Edit" word, a double click on the row opens it, and the page says so.
        foreach (var path in new[] { "/categories", "/products", "/stores", "/stock?store=" + b.Main })
        {
            var html = await b.Client.GetStringAsync(path);
            html.ShouldNotContain(">Edit<", customMessage: path);
            html.ShouldContain("Double-click</span>", customMessage: path);
        }

        (await b.Client.GetStringAsync($"/categories/{category}?saved=1")).ShouldContain("data-popup-done>Drinks is saved.");
    }
}
