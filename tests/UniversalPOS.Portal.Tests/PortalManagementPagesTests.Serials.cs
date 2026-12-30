using System.Net;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Catalog;

namespace UniversalPOS.Portal.Tests;

/// <summary>Items with serial numbers through the real pages (docs/SPRINT-38.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    [Fact]
    public async Task Serial_numbers_and_warranty_are_asked_for_computers_and_gadgets_only()
    {
        const string card = "<h2 class=\"card-title\">Serial numbers and warranty</h2>";
        const string whenTicked = "class=\"card for-gadgets\"";
        var b = await SignedInAsync();

        // Adding: in the Store they wait for the tick at Computers and gadgets; in that service they are always there.
        var store = await b.Client.GetStringAsync("/products/new?service=store");
        store.ShouldContain("class=\"part for-gadgets\"");
        store.ShouldContain("name=\"area\" value=\"Gadgets\"");
        var gadgets = await b.Client.GetStringAsync("/products/new?service=gadgets");
        gadgets.ShouldContain("name=\"serials\"");
        gadgets.ShouldNotContain("for-gadgets");
        (await b.Client.GetStringAsync("/stock/receive?service=store")).ShouldNotContain("name=\"new.serials\"");
        (await b.Client.GetStringAsync("/stock/receive?service=gadgets")).ShouldContain("name=\"new.serials\"");

        // Editing: the same for a plain item; one that has a warranty keeps showing it, wherever it is used.
        var coke = await AddCokeAsync(b);
        var path = $"/products/{coke}?service=store";
        var page = await b.Client.GetStringAsync(path);
        page.ShouldContain(whenTicked);
        await using (var db = factory.OpenAll())
        {
            var row = await db.MasterRecords.SingleAsync(x => x.Id == coke);
            var payload = System.Text.Json.Nodes.JsonNode.Parse(row.Payload)!.AsObject();
            payload["warrantyMonths"] = 6;
            payload["warrantyBy"] = "Store";
            row.Payload = payload.ToJsonString();
            await db.SaveChangesAsync();
        }

        page = await b.Client.GetStringAsync(path);
        page.ShouldContain(card);
        page.ShouldNotContain("for-gadgets");
    }

    [Fact]
    public async Task Owner_receives_corrects_sends_and_finds_units_with_serial_numbers()
    {
        var b = await SignedInAsync();
        var pc = SeedIds.For(b.Tenant, "unit:PC");
        async Task<string> SendAsync(string path, string page, Dictionary<string, string> fields) =>
            Text(await (await PostAsync(b.Client, path, page, fields)).Content.ReadAsStringAsync());

        // The product, with its serial kind and warranty; what was typed stays after a mistake.
        var page = await b.Client.GetStringAsync("/products/new?service=gadgets");
        var product = Guid.Parse(FormId().Match(page).Groups[1].Value);
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "newproduct", ["id"] = product.ToString(), ["sku"] = "000001", ["name"] = "RTX 4060", ["type"] = "Stock", ["unit"] = pc.ToString(),
            ["tax"] = SeedIds.For(b.Tenant, "tax:VAT").ToString(), ["price"] = "20000", ["serials"] = "Serial", ["specs"] = "8 GB", ["wdays"] = "a week", ["wmonths"] = "12",
            ["wby"] = "Supplier",
        };
        var refused = await SendAsync("/products/new?service=gadgets", page, fields);
        refused.ShouldContain("Type the warranty days and months as whole numbers");
        refused.ShouldContain("<option value=\"Serial\" selected");
        fields["wdays"] = "7";
        (await PostAsync(b.Client, "/products/new?service=gadgets", page, fields)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var edit = await b.Client.GetStringAsync($"/products/{product}");
        Text(edit).ShouldContain("name=\"wdays\" class=\"input\" inputmode=\"numeric\" value=\"7\"");

        // A delivery: refused with a serial twice, kept as typed, then received.
        page = await b.Client.GetStringAsync("/stock/receive");
        Text(page).ShouldContain($"data-product=\"{product}\" data-serials=\"Serial\"");
        var id = FormId().Match(page).Groups[1].Value;
        fields = new()
        {
            ["_handler"] = "receive", ["id"] = id, ["page"] = Guid.CreateVersion7().ToString(), ["store"] = b.Main.ToString(), ["supplier"] = "PC Supplier",
            ["item.0"] = "RTX 4060 · PC · 000001", ["quantity.0"] = "", ["cost.0"] = "15000", ["serials.0"] = "SN-1\r\nSN-1",
        };
        refused = await SendAsync("/stock/receive", page, fields);
        refused.ShouldContain("SN-1 is scanned twice");
        refused.ShouldContain("SN-1\r\nSN-1</textarea>");

        // Finished later, on another device: the serials are still there.
        fields["later"] = "1";
        await PostAsync(b.Client, "/stock/receive", page, fields);
        Text(await b.Client.GetStringAsync($"/stock/receive?draft={id}")).ShouldContain("SN-1\r\nSN-1</textarea>");
        fields.Remove("later");
        fields["basis"] = fields["page"];
        fields["serials.0"] = "sn-1\r\nsn-2\r\nsn-3\r\nsn-4";
        (await PostAsync(b.Client, "/stock/receive", page, fields)).Headers.Location!.ToString().ShouldEndWith($"stock/changes/{id}?saved=1");
        var change = Text(await b.Client.GetStringAsync($"/stock/changes/{id}"));
        change.ShouldContain("4 serial numbers");
        change.ShouldContain("<li>SN-3</li>");

        // Its stock page: one taken out, one found.
        var item = $"/stock/{b.Main}/{product}";
        page = await b.Client.GetStringAsync(item);
        Text(page).ShouldContain("Serial numbers in stock (4)");
        (await SendAsync(item, page, Correction("TakeOut", "1", null))).ShouldContain("choose the serial number of each unit");
        (await SendAsync(item, page, Correction("TakeOut", "", "SN-4"))).ShouldContain("Saved as WEB-");
        (await SendAsync(item, page, Correction("Add", "2", null, "SN-5"))).ShouldContain("1 of 5 in stock have no serial number yet");
        (await SendAsync(item, page, new() { ["_handler"] = "register", ["missing"] = "SN-1" })).ShouldContain("SN-1 is already in stock");
        (await SendAsync(item, page, new() { ["_handler"] = "register", ["missing"] = "SN-6" })).ShouldContain("1 serial number added to the list.");

        // Two go to the other branch; one arrives, one is lost.
        var path = $"/transfers/new?from={b.Main}";
        page = await b.Client.GetStringAsync(path);
        Text(page).ShouldContain($"<option value=\"SN-6\" data-product=\"{product}\"></option>");
        id = FormId().Match(page).Groups[1].Value;
        fields = new()
        {
            ["_handler"] = "transfer", ["id"] = id, ["from"] = b.Main.ToString(), ["to"] = b.Branch2.ToString(), ["item.0"] = "RTX 4060 · PC · 000001", ["quantity.0"] = "2",
        };
        (await SendAsync(path, page, fields)).ShouldContain("choose the serial number of each unit (0 of 2 chosen)");
        fields["serials.0"] = "SN-1\r\nSN-2";
        (await PostAsync(b.Client, path, page, fields)).Headers.Location!.ToString().ShouldEndWith($"transfers/{id}?sent=1");
        var one = $"/transfers/{id}";
        page = await b.Client.GetStringAsync(one);
        Text(page).ShouldContain("name=\"serial.1\" value=\"SN-2\" checked");
        var got = await SendAsync(one, page, new() { ["_handler"] = "receive", ["id"] = Guid.CreateVersion7().ToString(), ["units.1"] = "1", ["serial.1"] = "SN-2", ["rest"] = "no" });
        got.ShouldContain("Received. The items are in Town branch's stock");
        got.ShouldContain("Settle what is missing");
        got.ShouldNotContain("name=\"serial.1\" value=\"SN-2\"");
        (await SendAsync(one, got, new() { ["_handler"] = "settle", ["id"] = Guid.CreateVersion7().ToString(), ["units.1"] = "1", ["serial.1"] = "SN-1", ["how"] = "loss" }))
            .ShouldContain("Recorded as a loss of Main store.");

        // The list and one unit.
        var list = Text(await b.Client.GetStringAsync("/serials"));
        list.ShouldContain("Serial numbers</span>"); // in the menu
        list.ShouldContain(">SN-2</a>");
        list.ShouldNotContain(">SN-1</a>"); // gone
        list.ShouldNotContain(">SN-4</a>");
        Text(await b.Client.GetStringAsync("/serials?show=all&q=sn-1")).ShouldContain(">SN-1</a>");
        Text(await b.Client.GetStringAsync($"/serials?store={b.Branch2}")).ShouldNotContain(">SN-3</a>");
        var unit = $"/serials/unit?store={b.Main}&item={product}&sn=SN-3";
        page = await b.Client.GetStringAsync(unit);
        Text(page).ShouldContain("PC Supplier");
        Text(page).ShouldContain("Owner portal");
        (await SendAsync(unit, page, new() { ["_handler"] = "off", ["reason"] = "Typed wrong" })).ShouldContain("Taken off the list.");
        Text(await b.Client.GetStringAsync("/serials")).ShouldNotContain(">SN-3</a>");
        Text(await b.Client.GetStringAsync($"/serials/unit?store={b.Main}&item={product}&sn=NOPE")).ShouldContain("Serial number not found");

        Dictionary<string, string> Correction(string kind, string quantity, string? unitOut, string? serials = null) => new()
        {
            ["_handler"] = "correct", ["id"] = Guid.CreateVersion7().ToString(), ["shown"] = "0", ["kind"] = kind, ["quantity"] = quantity, ["unit"] = pc.ToString(),
            ["reason"] = "Other", ["unitout"] = unitOut ?? string.Empty, ["serials"] = serials ?? string.Empty,
        };
    }
}
