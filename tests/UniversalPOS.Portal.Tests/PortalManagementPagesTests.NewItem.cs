using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Catalog;

namespace UniversalPOS.Portal.Tests;

/// <summary>A new product from the middle of a delivery (docs/SPRINT-32.md): nothing typed is lost and nothing is received too early.</summary>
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
        page.ShouldMatch("<dialog id=\"ask-new\"(?![^>]* open)"); // the question about an unknown barcode, closed until one is scanned
        var fields = new Dictionary<string, string> { ["_handler"] = "receive", ["id"] = Guid.CreateVersion7().ToString(), ["reference"] = "DR-1", ["newitem"] = "open" };
        var open = Text(await (await PostAsync(b.Client, "/stock/receive", page, fields)).Content.ReadAsStringAsync());
        open.ShouldMatch("<dialog id=\"new-item\"[^>]* open");
        open.ShouldContain("value=\"DR-1\"");
        open.ShouldNotContain("role=\"alert\">");
    }

    private static Dictionary<string, string> Scanned(string page, params string[] items)
    {
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "receive", ["id"] = FormId().Match(page).Groups[1].Value, ["page"] = PageId().Match(page).Groups[1].Value,
            ["basis"] = Basis().Match(page).Groups[1].Value, ["supplier"] = "Mega Trading",
        };
        for (var i = 0; i < items.Length; i++)
        {
            fields[$"item.{i}"] = items[i];
        }

        return fields;
    }

    [GeneratedRegex("name=\"page\" value=\"([0-9a-f-]{36})\"")]
    private static partial Regex PageId();

    [GeneratedRegex("name=\"basis\"(?: value=\"([0-9a-f-]{36})\")?")]
    private static partial Regex Basis();

    [Fact]
    public async Task An_unfinished_delivery_is_kept_and_finished_later_on_another_device()
    {
        var b = await SignedInAsync();
        await AddProductAsync(b, "000001", "Lucky item", new() { ["barcode"] = "LUCKY-1" });
        var page = await b.Client.GetStringAsync("/stock/receive");
        page.ShouldContain("data-codes=\"LUCKY-1&#xA;000001\"");
        page.ShouldNotContain("Unfinished deliveries");

        // While scanning: kept as typed, also half filled in and with an unknown barcode; nothing in the stock.
        (await (await PostAsync(b.Client, "/stock/receive/keep", page, Scanned(page))).Content.ReadAsStringAsync()).ShouldBe("empty");
        var typed = Scanned(page, "LUCKY-1", "4809999");
        typed["remark.0"] = "box torn";
        (await (await PostAsync(b.Client, "/stock/receive/keep", page, typed)).Content.ReadAsStringAsync()).ShouldBe("kept");
        (await (await PostAsync(b.Client, "/stock/receive/keep", page, typed)).Content.ReadAsStringAsync()).ShouldBe("kept"); // the same page again
        typed.Remove("__RequestVerificationToken");
        (await b.Client.PostAsync("/stock/receive/keep", new FormUrlEncodedContent(typed))).StatusCode.ShouldBe(HttpStatusCode.BadRequest); // not from the page

        typed["later"] = "1";
        var later = await PostAsync(b.Client, "/stock/receive", page, typed);
        later.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var list = Text(await b.Client.GetStringAsync("/stock/receive?later=1"));
        await SaveAsync("receive-later", list);
        list.ShouldContain("Nothing is in the stock yet");
        list.ShouldContain("Mega Trading, 2 items");
        var draft = Regex.Match(list, "stock/receive\\?draft=([0-9a-f-]{36})").Groups[1].Value;
        draft.ShouldBe(typed["id"]);
        await using (var db = factory.OpenAll())
        {
            (await db.StockMovements.CountAsync(m => m.TenantId == b.Tenant)).ShouldBe(0);
        }

        // Another business sees nothing of it.
        var other = await SignedInAsync();
        Text(await other.Client.GetStringAsync("/stock/receive")).ShouldNotContain("Unfinished deliveries");
        Text(await other.Client.GetStringAsync($"/stock/receive?draft={draft}")).ShouldNotContain("Mega Trading");

        // Opened on two devices: the second one to write is told, and can't receive an old list either.
        var phone = await b.Client.GetStringAsync($"/stock/receive?draft={draft}");
        var computer = await b.Client.GetStringAsync($"/stock/receive?draft={draft}");
        Text(phone).ShouldContain("value=\"box torn\"");
        await SaveAsync("receive-draft", phone);
        (await PostAsync(b.Client, "/stock/receive/keep", phone, Scanned(phone, "LUCKY-1", "000001"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        var stale = await PostAsync(b.Client, "/stock/receive/keep", computer, Scanned(computer, "LUCKY-1"));
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await stale.Content.ReadAsStringAsync()).ShouldContain("changed on another device");
        var old = new Dictionary<string, string>(Scanned(computer, "LUCKY-1")) { ["quantity.0"] = "1", ["cost.0"] = "1", ["store"] = b.Main.ToString() };
        Text(await (await PostAsync(b.Client, "/stock/receive", computer, old)).Content.ReadAsStringAsync()).ShouldContain("changed on another device");

        // Received: all of it goes into the stock, the remark is only words, and it is no longer unfinished.
        var done = Scanned(phone, "LUCKY-1");
        (done["quantity.0"], done["cost.0"], done["remark.0"], done["store"]) = ("10", "7", "2 dented", b.Main.ToString());
        var received = await PostAsync(b.Client, "/stock/receive", phone, done);
        received.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var record = Text(await b.Client.GetStringAsync(received.Headers.Location));
        await SaveAsync("receive-remark", record);
        record.ShouldContain("Remark: 2 dented");
        await using (var db = factory.OpenAll())
        {
            (await db.StockBalances.SingleAsync(x => x.TenantId == b.Tenant)).OnHand.ShouldBe(10m);
            (await db.DeliveryDrafts.CountAsync(x => x.TenantId == b.Tenant)).ShouldBe(0);
        }

        // A keep that arrives late doesn't bring it back.
        await PostAsync(b.Client, "/stock/receive/keep", phone, done);
        Text(await b.Client.GetStringAsync("/stock/receive")).ShouldNotContain("Unfinished deliveries");
        Text(await b.Client.GetStringAsync($"/stock/receive?draft={draft}")).ShouldContain("no longer unfinished");
    }

    [Fact]
    public async Task An_unfinished_delivery_can_be_thrown_away_and_a_long_remark_is_refused()
    {
        var b = await SignedInAsync();
        await AddProductAsync(b, "000001", "Lucky item", new() { ["barcode"] = "LUCKY-1" });
        var page = await b.Client.GetStringAsync("/stock/receive");
        var typed = Scanned(page, "LUCKY-1");
        (typed["quantity.0"], typed["cost.0"], typed["store"], typed["remark.0"]) = ("1", "1", b.Main.ToString(), new string('x', 121));
        Text(await (await PostAsync(b.Client, "/stock/receive", page, typed)).Content.ReadAsStringAsync()).ShouldContain("remark can have at most 120");
        await PostAsync(b.Client, "/stock/receive/keep", page, typed);
        var list = await b.Client.GetStringAsync("/stock/receive");
        list.ShouldContain("Unfinished deliveries");
        (await PostAsync(b.Client, "/stock/receive", list, new() { ["_handler"] = $"drop-{typed["id"]}", ["drop"] = typed["id"] })).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await b.Client.GetStringAsync("/stock/receive")).ShouldNotContain("Unfinished deliveries");
    }
}
