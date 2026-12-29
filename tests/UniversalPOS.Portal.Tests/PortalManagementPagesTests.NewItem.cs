using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Catalog;

namespace UniversalPOS.Portal.Tests;

/// <summary>A new product from the middle of a delivery (docs/SPRINT-31.md): nothing typed is lost and nothing is received too early.</summary>
public sealed partial class PortalManagementPagesTests
{
    [GeneratedRegex("name=\"new\\.id\" value=\"([0-9a-f-]{36})\"")]
    private static partial Regex NewItemId();

    [Fact]
    public async Task A_product_is_added_without_leaving_the_delivery()
    {
        var b = await SignedInAsync();
        await AddProductAsync(b, "000001", "Known item", new() { ["barcode"] = "KNOWN-1" });
        var page = await b.Client.GetStringAsync($"/stock/receive?store={b.Main}");
        page.ShouldMatch("<dialog id=\"new-item\"(?![^>]* open)[^>]*>\\s*<fieldset[^>]* disabled");
        await SaveAsync("receive-new", page);
        var document = Guid.Parse(FormId().Match(page).Groups[1].Value);
        var item = NewItemId().Match(page).Groups[1].Value;
        var delivery = new Dictionary<string, string>
        {
            ["_handler"] = "receive", ["id"] = document.ToString(), ["store"] = b.Main.ToString(), ["reference"] = "DR-778", ["paid"] = "full",
            ["item.0"] = "KNOWN-1", ["quantity.0"] = "3", ["cost.0"] = "10", ["item.1"] = "Bagong sabon", ["quantity.1"] = "", ["cost.1"] = "",
        };
        var add = new Dictionary<string, string>(delivery)
        {
            ["newitem"] = "add", ["new.id"] = item, ["new.line"] = "1", ["new.name"] = "Bagong sabon", ["new.sku"] = "000002", ["new.barcode"] = "SABON-1",
            ["new.unit"] = SeedIds.For(b.Tenant, "unit:PC").ToString(), ["new.tax"] = SeedIds.For(b.Tenant, "tax:VAT").ToString(), ["new.price"] = "x",
            ["new.newbrand"] = "Champion", ["new.packunit"] = SeedIds.For(b.Tenant, "unit:BOX").ToString(), ["new.packholds"] = "24", ["new.packprice"] = "270",
        };

        // Something wrong: the pop-up comes back open, with everything in it and behind it.
        var wrong = Text(await (await PostAsync(b.Client, "/stock/receive", page, add)).Content.ReadAsStringAsync());
        wrong.ShouldMatch("<dialog id=\"new-item\"[^>]* open");
        wrong.ShouldContain("is not a number");
        wrong.ShouldContain("value=\"Champion\"");
        wrong.ShouldContain("value=\"DR-778\"");
        NewItemId().Match(wrong).Groups[1].Value.ShouldBe(item);
        await SaveAsync("receive-new-wrong", wrong);

        // Enter pressed on the delivery's own button while the pop-up is open: nothing is received.
        var early = Text(await (await PostAsync(b.Client, "/stock/receive", page, new(add) { ["newitem"] = "" })).Content.ReadAsStringAsync());
        early.ShouldContain("not added yet");

        add["new.price"] = "12.50";
        var added = await PostAsync(b.Client, "/stock/receive", page, add);
        added.StatusCode.ShouldBe(HttpStatusCode.OK);
        var after = Text(await added.Content.ReadAsStringAsync());
        await SaveAsync("receive-new-added", after);
        after.ShouldContain("Bagong sabon is added and on the delivery below.");
        after.ShouldContain($"name=\"id\" value=\"{document}\"");
        after.ShouldContain("value=\"DR-778\"");
        after.ShouldMatch("name=\"item.0\"[^>]*value=\"KNOWN-1\"");
        var label = Regex.Match(after, "name=\"item.1\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        label.ShouldStartWith("Bagong sabon · BOX of 24 PC");
        after.ShouldMatch("name=\"quantity.1\"[^>]* autofocus");
        after.ShouldNotMatch("<dialog id=\"new-item\"[^>]* open");
        NewItemId().Match(after).Groups[1].Value.ShouldNotBe(item);
        after.ShouldNotContain("value=\"Champion\"");
        await using (var db = factory.OpenAll())
        {
            (await db.StockMovements.CountAsync(m => m.TenantId == b.Tenant)).ShouldBe(0); // the delivery waits for its own button
        }

        // The same pop-up sent twice adds one product.
        (await PostAsync(b.Client, "/stock/receive", page, add)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Then the whole delivery at once.
        delivery["item.1"] = label;
        delivery["quantity.1"] = "2";
        delivery["cost.1"] = "240";
        (await PostAsync(b.Client, "/stock/receive", after, delivery)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await using (var db = factory.OpenAll())
        {
            var product = await db.Products.SingleAsync(p => p.TenantId == b.Tenant && p.Name == "Bagong sabon");
            (await db.StockBalances.SingleAsync(x => x.TenantId == b.Tenant && x.ProductId == product.Id)).OnHand.ShouldBe(48m);
            (await db.StockMovements.CountAsync(m => m.TenantId == b.Tenant)).ShouldBe(2);
        }
    }

    [Fact]
    public async Task The_first_product_can_come_from_a_delivery_and_scripts_are_not_needed()
    {
        var b = await SignedInAsync();
        var page = await b.Client.GetStringAsync("/stock/receive");
        page.ShouldContain("data-popup=\"new-item\"");
        var fields = new Dictionary<string, string> { ["_handler"] = "receive", ["id"] = Guid.CreateVersion7().ToString(), ["reference"] = "DR-1", ["newitem"] = "open" };
        var open = Text(await (await PostAsync(b.Client, "/stock/receive", page, fields)).Content.ReadAsStringAsync());
        open.ShouldMatch("<dialog id=\"new-item\"[^>]* open");
        open.ShouldContain("value=\"DR-1\"");
        open.ShouldNotContain("role=\"alert\">");
    }
}
