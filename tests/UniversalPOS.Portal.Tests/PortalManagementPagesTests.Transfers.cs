using System.Net;
using UniversalPOS.Application.Catalog;

namespace UniversalPOS.Portal.Tests;

/// <summary>Stock transfers through the real pages (docs/SPRINT-37.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    [Fact]
    public async Task Owner_sends_receives_settles_and_cancels_transfers()
    {
        var b = await SignedInAsync();
        var (kg, sack) = (SeedIds.For(b.Tenant, "unit:KG"), SeedIds.For(b.Tenant, "unit:SACK"));
        var page = await b.Client.GetStringAsync("/products/new?service=store");
        var product = Guid.Parse(FormId().Match(page).Groups[1].Value);
        (await PostAsync(b.Client, "/products/new?service=store", page, new()
        {
            ["_handler"] = "newproduct", ["id"] = product.ToString(), ["sku"] = "000001", ["name"] = "Hog grower feed", ["type"] = "Stock", ["unit"] = kg.ToString(),
            ["tax"] = SeedIds.For(b.Tenant, "tax:VAT-EXEMPT").ToString(), ["price"] = "46", [$"open.{b.Main}"] = "200", [$"cost.{b.Main}"] = "36",
            ["pack.unit.0"] = sack.ToString(), ["pack.holds.0"] = "50", ["pack.price.0"] = "2,150", ["pack.code.0"] = "4800016641503",
        })).StatusCode.ShouldBe(HttpStatusCode.Redirect);

        Text(await b.Client.GetStringAsync("/transfers")).ShouldContain("No transfers yet.");
        Text(await b.Client.GetStringAsync("/transfers/new")).ShouldContain("Choose a branch…");
        Text(await b.Client.GetStringAsync($"/transfers/new?from={b.Branch2}")).ShouldContain("Town branch has nothing in stock");
        var path = $"/transfers/new?from={b.Main}";
        page = await b.Client.GetStringAsync(path);
        Text(page).ShouldContain("data-stock=\"4 SACK (200 KG)\"");
        var id = FormId().Match(page).Groups[1].Value;
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "transfer", ["id"] = id, ["from"] = b.Main.ToString(), ["to"] = b.Branch2.ToString(), ["notes"] = "Truck 1",
            ["item.0"] = "Hog grower feed · SACK of 50 KG · 000001", ["quantity.0"] = "5",
        };
        var refused = Text(await (await PostAsync(b.Client, path, page, fields)).Content.ReadAsStringAsync());
        refused.ShouldContain("only 200 KG in stock at Main store now, so 250 KG can't be taken out");
        refused.ShouldContain("value=\"Truck 1\""); // nothing typed is lost
        refused.ShouldContain($"name=\"id\" value=\"{id}\"");
        fields["quantity.0"] = "3";
        var sent = await PostAsync(b.Client, path, page, fields);
        sent.Headers.Location!.ToString().ShouldEndWith($"transfers/{id}?sent=1");

        var one = $"/transfers/{id}";
        page = await b.Client.GetStringAsync(one);
        Text(page).ShouldContain("TRF-WEB-000001");
        Text(page).ShouldContain("Cancel this transfer");
        Text(await b.Client.GetStringAsync("/transfers?show=open")).ShouldContain("₱5,400.00 on the way");

        // 2.5 of 3 sacks arrive; then the half sack is settled.
        var got = Text(await (await PostAsync(b.Client, one, page, new()
        {
            ["_handler"] = "receive", ["id"] = FormId().Match(page).Groups[1].Value, ["quantity.1"] = "2.5", ["base.1"] = "0", ["rest"] = "no",
        })).Content.ReadAsStringAsync());
        got.ShouldContain("Received. The items are in Town branch's stock");
        got.ShouldContain("Settle what is missing");
        got.ShouldContain("0.5 SACK (25 KG)");
        got.ShouldNotContain("Cancel this transfer");
        Text(await b.Client.GetStringAsync("/")).ShouldContain($"/transfers/{id}"); // the dashboard points at it
        var lost = Text(await (await PostAsync(b.Client, one, got, new()
        {
            ["_handler"] = "settle", ["id"] = Guid.CreateVersion7().ToString(), ["quantity.1"] = "0.5", ["base.1"] = "0", ["how"] = "loss", ["note"] = "Torn on the road",
        })).Content.ReadAsStringAsync());
        lost.ShouldContain("Recorded as a loss of Main store.");
        lost.ShouldContain("Torn on the road");
        Text(await b.Client.GetStringAsync("/transfers?show=open")).ShouldContain("Everything is received and settled.");
        var stock = Text(await b.Client.GetStringAsync($"/stock/{b.Branch2}/{product}"));
        stock.ShouldContain("125 KG");
        stock.ShouldContain($"<a href=\"transfers/{id}\">Portal, transfer</a>");

        // Another one, called off.
        page = await b.Client.GetStringAsync(path);
        (fields["id"], fields["quantity.0"]) = (FormId().Match(page).Groups[1].Value, "1");
        await PostAsync(b.Client, path, page, fields);
        one = $"/transfers/{fields["id"]}";
        page = await b.Client.GetStringAsync(one);
        var off = Text(await (await PostAsync(b.Client, one, page, new() { ["_handler"] = "cancel", ["id"] = Guid.CreateVersion7().ToString(), ["sure"] = "yes" })).Content.ReadAsStringAsync());
        off.ShouldContain("Cancelled. The items are back in Main store's stock.");
        Text(await b.Client.GetStringAsync($"/stock/{b.Main}/{product}")).ShouldContain("50 KG");
        Text(await b.Client.GetStringAsync("/reports?tab=transfers")).ShouldContain("TRF-WEB-000002");
        (await b.Client.GetAsync($"/transfers/{Guid.CreateVersion7()}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
