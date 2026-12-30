using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Portal.Tests;

/// <summary>Adding a product in steps, and the branches that sell it, through the real pages (docs/SPRINT-44.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    private async Task<JsonObject> ProductRecordAsync(Guid id)
    {
        await using var db = factory.OpenAll();
        return JsonNode.Parse((await db.MasterRecords.AsNoTracking().SingleAsync(x => x.Id == id)).Payload)!.AsObject();
    }

    [Fact]
    public async Task Adding_a_product_asks_only_what_there_is_to_choose()
    {
        var b = await SignedInAsync();

        // Every service has its own Add product; the list of all services and an old address have none.
        var all = Text(await b.Client.GetStringAsync("/products"));
        all.ShouldNotContain("data-popup-link><svg"); // no Add product button, only the quick search
        all.ShouldNotContain("href=\"products/new\"");
        all.ShouldContain("open its service in the menu");
        all.ShouldContain("Add a product to Computers & gadgets"); // the quick search
        Text(await b.Client.GetStringAsync("/products?service=gadgets")).ShouldContain("href=\"products/new?service=gadgets\" data-popup-link");
        using (var old = await b.Client.GetAsync("/products/new"))
        {
            old.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            old.Headers.Location!.ToString().ShouldEndWith("products");
        }

        // Only the boxes of the service come, then the branches.
        var food = await b.Client.GetStringAsync("/products/new?service=food");
        food.ShouldContain("pick-service is-food");
        food.ShouldNotContain("name=\"brand\"");
        food.ShouldContain("value=\"Menu\"");
        food.ShouldContain("data-step=\"Which branches sell it?\"");
        await AddGroupAsync(b, "brands", "Kopiko");
        var store = await b.Client.GetStringAsync("/products/new?service=store");
        store.ShouldNotContain("value=\"Menu\"");
        store.ShouldNotContain("is-food");
        store.ShouldContain(">Select brand</option>");

        // One branch: nothing to ask, however many counters it has.
        await using (var db = factory.OpenAll())
        {
            await db.Branches.Where(x => x.Id == b.Branch2).ExecuteDeleteAsync();
        }

        var one = await b.Client.GetStringAsync("/products/new?service=store");
        one.ShouldNotContain("Which branches sell it?");
        one.ShouldNotContain("name=\"branches\"");
        System.Text.RegularExpressions.Regex.Count(one, "data-step=\"").ShouldBe(1);
    }

    [Fact]
    public async Task A_dish_takes_only_the_boxes_of_its_service_and_only_the_ticked_branch()
    {
        var b = await SignedInAsync();
        var page = await b.Client.GetStringAsync("/products/new?service=food");
        var id = Guid.Parse(FormId().Match(page).Groups[1].Value);
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "newproduct", ["id"] = id.ToString(), ["sku"] = "ADOBO", ["name"] = "Pork adobo", ["price"] = "75",
            ["tax"] = SeedIds.For(b.Tenant, "tax:VAT").ToString(), ["type"] = "Menu", ["unit"] = SeedIds.For(b.Tenant, "unit:PC").ToString(),
            // Not on this form.
            ["newBrand"] = "Kopiko", ["serials"] = "Serial", ["wmonths"] = "12",
            ["branches"] = "some",
        };
        async Task<string> Refused() => Text(await (await PostAsync(b.Client, "/products/new?service=food", page, fields)).Content.ReadAsStringAsync());
        var none = await Refused();
        none.ShouldContain("Tick at least one branch");
        none.ShouldContain("data-step-on=\"Which branches sell it?\"");
        none.ShouldContain("value=\"Pork adobo\"");

        fields["soldAt"] = b.Main.ToString();
        fields[$"price.{b.Branch2}"] = "80";
        (await Refused()).ShouldContain("You typed a price or opening stock for Town branch");
        fields.Remove($"price.{b.Branch2}");
        fields["soldAt"] = Guid.NewGuid().ToString();
        (await Refused()).ShouldContain("That branch is not in your business"); // a branch of someone else
        await using (var db = factory.OpenAll())
        {
            (await db.MasterRecords.AnyAsync(x => x.Id == id)).ShouldBeFalse();
        }

        fields["soldAt"] = b.Main.ToString();
        (await PostAsync(b.Client, "/products/new?service=food", page, fields)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var saved = await ProductRecordAsync(id);
        saved["type"]!.GetValue<string>().ShouldBe("Menu");
        saved["areas"]!.GetValue<string>().ShouldBe("Carinderia");
        saved["baseUnitId"]!.GetValue<Guid>().ShouldBe(SeedIds.For(b.Tenant, "unit:PC"));
        saved["brandId"].ShouldBeNull();
        saved["serialTracking"]!.GetValue<string>().ShouldBe("None");
        saved["soldAt"]!.AsArray().Select(x => x!.GetValue<Guid>()).ShouldBe([b.Main]);
        Text(await b.Client.GetStringAsync("/products")).ShouldContain("Only at Main store");
    }

    [Fact]
    public async Task A_branch_with_stock_stays_and_one_that_does_not_sell_an_item_gets_none()
    {
        var b = await SignedInAsync();
        var coke = await AddCokeAsync(b); // 40 at the main branch
        var path = $"/products/{coke}?service=store";
        async Task<HttpResponseMessage> SaveAsync(string branches, params Guid[] ticked)
        {
            var page = await b.Client.GetStringAsync(path);
            var form = new List<KeyValuePair<string, string>>
            {
                new("__RequestVerificationToken", System.Text.RegularExpressions.Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value),
                new("_handler", "product"), new("version", System.Text.RegularExpressions.Regex.Match(page, "name=\"version\" value=\"(\\d+)\"").Groups[1].Value),
                new("name", "Coke 290 ml"), new("active", "true"), new("branches", branches),
            };
            form.AddRange(ticked.Select(t => new KeyValuePair<string, string>("soldAt", t.ToString())));
            using var content = new FormUrlEncodedContent(form);
            return await b.Client.PostAsync(path, content);
        }

        Text(await (await SaveAsync("some", b.Branch2)).Content.ReadAsStringAsync()).ShouldContain("Main store still has 40 of Coke 290 ml");
        (await ProductRecordAsync(coke))["soldAt"].ShouldBeNull();
        Text(await b.Client.GetStringAsync($"/stock?store={b.Branch2}")).ShouldContain("Coke 290 ml");

        Text(await (await SaveAsync("some", b.Main)).Content.ReadAsStringAsync()).ShouldContain("Saved.");
        Text(await b.Client.GetStringAsync($"/stock?store={b.Branch2}")).ShouldNotContain("Coke 290 ml");
        Text(await b.Client.GetStringAsync($"/stock?store={b.Main}")).ShouldContain("Coke 290 ml");

        // Neither a delivery nor a transfer brings goods to a branch that would not show them.
        var receive = await b.Client.GetStringAsync("/stock/receive");
        Text(await (await PostAsync(b.Client, "/stock/receive", receive, new()
        {
            ["_handler"] = "receive", ["id"] = FormId().Match(receive).Groups[1].Value, ["store"] = b.Branch2.ToString(), ["item.0"] = "COKE-1", ["quantity.0"] = "5", ["cost.0"] = "10",
        })).Content.ReadAsStringAsync()).ShouldContain("Coke 290 ml is not sold at Town branch");
        var from = $"/transfers/new?from={b.Main}";
        var send = await b.Client.GetStringAsync(from);
        Text(await (await PostAsync(b.Client, from, send, new()
        {
            ["_handler"] = "transfer", ["id"] = FormId().Match(send).Groups[1].Value, ["from"] = b.Main.ToString(), ["to"] = b.Branch2.ToString(), ["item.0"] = "COKE-1", ["quantity.0"] = "5",
        })).Content.ReadAsStringAsync()).ShouldContain("Coke 290 ml is not sold at Town branch");

        Text(await (await SaveAsync("all")).Content.ReadAsStringAsync()).ShouldContain("Saved.");
        (await ProductRecordAsync(coke))["soldAt"]!.AsArray().Count.ShouldBe(0);
        Text(await b.Client.GetStringAsync($"/stock?store={b.Branch2}")).ShouldContain("Coke 290 ml");
    }
}
