using System.Net;
using System.Text.RegularExpressions;
using UniversalPOS.Application.Catalog;

namespace UniversalPOS.Portal.Tests;

/// <summary>Every service has its own forms: nothing of another service is in them (docs/SPRINT-44.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    private static async Task<Guid> AddInAsync(Business b, string service, string sku, string name, string category, string? brand)
    {
        var path = "/products/new?service=" + service;
        var page = await b.Client.GetStringAsync(path);
        var id = Guid.Parse(FormId().Match(page).Groups[1].Value);
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "newproduct", ["id"] = id.ToString(), ["sku"] = sku, ["name"] = name, ["type"] = "Stock", ["price"] = "25", ["newCategory"] = category,
            ["unit"] = SeedIds.For(b.Tenant, "unit:PC").ToString(), ["tax"] = SeedIds.For(b.Tenant, "tax:VAT").ToString(), ["barcode"] = "BAR-" + sku,
        };
        if (brand is not null)
        {
            fields["newBrand"] = brand;
        }

        var added = await PostAsync(b.Client, path, page, fields);
        added.StatusCode.ShouldBe(HttpStatusCode.Redirect, Text(await added.Content.ReadAsStringAsync()));
        return id;
    }

    [Fact]
    public async Task Categories_and_brands_are_chosen_from_a_list_with_a_search_box()
    {
        var b = await SignedInAsync();
        var feeds = await AddGroupAsync(b, "categories", "Animal feeds");
        var hogs = await AddGroupAsync(b, "categories", "Hog feeds", feeds);
        var page = Text(await b.Client.GetStringAsync("/products/new?service=store"));
        page.ShouldContain("data-group-open=\"pick-category\"");
        page.ShouldContain("data-group-open=\"pick-brand\"");
        page.ShouldContain("<span class=\"pick-now pick-none\">Select category</span>");
        page.ShouldContain(">Animal feeds › Hog feeds</option>"); // the pop-up makes the groups from these paths

        var id = await AddProductAsync(b, "HOG-1", "Hog starter", new() { ["category"] = hogs.ToString() });
        Text(await b.Client.GetStringAsync($"/products/{id}")).ShouldContain("<span class=\"pick-now\">Animal feeds › Hog feeds</span>");
        Text(await b.Client.GetStringAsync($"/categories/{hogs}")).ShouldContain("<span class=\"pick-now\">Animal feeds</span>");
    }

    [Fact]
    public async Task Quantities_of_a_new_product_show_the_chosen_unit()
    {
        var b = await SignedInAsync();
        var kg = SeedIds.For(b.Tenant, "unit:KG");
        var page = await b.Client.GetStringAsync("/products/new?service=store");
        var text = Text(page);
        text.ShouldContain("aria-label=\"Opening stock at Main store\" /><span data-unit-of=\"unit\">PC</span>");
        text.ShouldContain("aria-label=\"Cost at Main store\" /><span>per <span data-unit-of=\"unit\">PC</span></span>");
        text.ShouldContain($"<option value=\"{kg}\" data-code=\"KG\">"); // js/portal.js puts the code of the chosen one beside the boxes

        // Sent back with a message, it still shows the unit that was chosen.
        var refused = Text(await (await PostAsync(b.Client, "/products/new?service=store", page, new()
        {
            ["_handler"] = "newproduct", ["id"] = FormId().Match(page).Groups[1].Value, ["sku"] = "000001", ["name"] = "Hog grower feed", ["type"] = "Stock", ["unit"] = kg.ToString(),
            ["tax"] = SeedIds.For(b.Tenant, "tax:VAT-EXEMPT").ToString(), ["price"] = "46", [$"open.{b.Main}"] = "many",
        })).Content.ReadAsStringAsync());
        refused.ShouldContain("role=\"alert\"");
        refused.ShouldContain("<span data-unit-of=\"unit\">KG</span>");
        refused.ShouldNotContain("<span data-unit-of=\"unit\">PC</span>");

        var id = await AddProductAsync(b, "HOG-1", "Hog starter");
        Text(await b.Client.GetStringAsync($"/products/{id}")).ShouldContain("aria-label=\"How many the new pack holds\" /><span>PC</span>");
    }

    [Fact]
    public async Task A_pack_line_with_only_a_unit_is_skipped_and_a_wrong_line_is_marked()
    {
        var b = await SignedInAsync();
        var (kg, sack) = (SeedIds.For(b.Tenant, "unit:KG").ToString(), SeedIds.For(b.Tenant, "unit:SACK").ToString());
        var page = await b.Client.GetStringAsync("/products/new?service=store");
        var id = FormId().Match(page).Groups[1].Value;
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "newproduct", ["id"] = id, ["sku"] = "000001", ["name"] = "Broiler feed", ["type"] = "Stock", ["unit"] = kg, ["price"] = "48",
            ["tax"] = SeedIds.For(b.Tenant, "tax:VAT-EXEMPT").ToString(), ["pack.unit.0"] = sack, ["pack.holds.0"] = "25", ["pack.price.0"] = "1,110",
            ["pack.unit.1"] = sack, ["pack.holds.1"] = "25", ["pack.price.1"] = "2,200", ["pack.unit.2"] = sack,
        };
        async Task<string> Refused() => Text(await (await PostAsync(b.Client, "/products/new?service=store", page, fields)).Content.ReadAsStringAsync());

        var twice = await Refused();
        twice.ShouldContain("class=\"field-error\">The product already has SACK 25 KG.</td>");
        Marked(twice, "pack.unit.").ShouldBe(["pack.unit.1"]);

        (fields["pack.unit.1"], fields["pack.holds.1"]) = (kg, "1");
        (await Refused()).ShouldContain("KG is the unit the product is counted in already");

        (fields["pack.unit.1"], fields["pack.holds.1"], fields["pack.price.1"]) = (sack, "", "");
        (fields["break.from.0"], fields["break.price.0"], fields["break.from.1"], fields["break.price.1"]) = ("20", "46", "10", "45");
        var dear = await Refused();
        dear.ShouldContain("<p class=\"field-error\">Quantity prices for KG: A larger quantity should have a lower price.</p>");
        Marked(dear, "break.from.").ShouldBe(["break.from.0"]); // the larger quantity, typed first

        fields["break.price.0"] = "";
        Marked(await Refused(), "break.from.").ShouldBe(["break.from.0"]);

        fields["break.price.0"] = "44";
        (await PostAsync(b.Client, "/products/new?service=store", page, fields)).StatusCode.ShouldBe(HttpStatusCode.Redirect);

        // The same on the product's own page, where what was typed for a new pack now stays after a message.
        var edit = await b.Client.GetStringAsync($"/products/{id}?service=store");
        var box = SeedIds.For(b.Tenant, "unit:BOX").ToString();
        var again = Text(await (await PostAsync(b.Client, $"/products/{id}?service=store", edit, new()
        {
            ["_handler"] = "product", ["version"] = Version().Match(edit).Groups[1].Value, ["name"] = "Broiler feed", ["active"] = "true", ["sku"] = "000001",
            ["tax"] = SeedIds.For(b.Tenant, "tax:VAT-EXEMPT").ToString(), [$"holds.{sack}"] = "25",
            ["new.unit.0"] = box, ["new.unit.1"] = box, ["new.holds.1"] = "", ["new.price.1"] = "500",
        })).Content.ReadAsStringAsync());
        again.ShouldContain("class=\"field-error\">Type how many KG one BOX holds.</td>");
        Marked(again, "new.unit.").ShouldBe(["new.unit.1"]);
        again.ShouldContain("value=\"500\"");
    }

    [Fact]
    public async Task The_same_pack_can_be_there_in_several_sizes()
    {
        var b = await SignedInAsync();
        var (kg, sack) = (SeedIds.For(b.Tenant, "unit:KG").ToString(), SeedIds.For(b.Tenant, "unit:SACK").ToString());
        var (small, big) = (SeedIds.Unit(b.Tenant, "SACK-25-KG"), SeedIds.Unit(b.Tenant, "SACK-50-KG"));
        var page = await b.Client.GetStringAsync("/products/new?service=store");
        var id = FormId().Match(page).Groups[1].Value;
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "newproduct", ["id"] = id, ["sku"] = "000001", ["name"] = "Broiler feed", ["type"] = "Stock", ["unit"] = kg, ["price"] = "47",
            ["tax"] = SeedIds.For(b.Tenant, "tax:VAT-EXEMPT").ToString(), ["pack.unit.0"] = kg, ["pack.holds.0"] = "0.5", ["pack.price.0"] = "25",
            ["pack.unit.1"] = sack, ["pack.holds.1"] = "25", ["pack.price.1"] = "1,150", ["pack.unit.2"] = sack, ["pack.holds.2"] = "50", ["pack.price.2"] = "2,300",
            ["break.unit.0"] = sack, ["break.from.0"] = "5", ["break.price.0"] = "1,100",
        };
        Text(await (await PostAsync(b.Client, "/products/new?service=store", page, fields)).Content.ReadAsStringAsync()).ShouldContain("more than one size of SACK");
        fields["break.from.0"] = fields["break.price.0"] = "";
        (await PostAsync(b.Client, "/products/new?service=store", page, fields)).StatusCode.ShouldBe(HttpStatusCode.Redirect);

        page = Text(await b.Client.GetStringAsync($"/products/{id}?service=store"));
        page.ShouldContain("<strong>PACK 0.5 KG</strong>");
        page.ShouldContain($"name=\"holds.{small}\" class=\"input input--num\" inputmode=\"decimal\" value=\"25\" readonly");
        page.ShouldContain("price per SACK 50 KG");
        page.ShouldContain($"<option value=\"{big}\">SACK 50 KG</option>"); // a quantity price says which size
        page.ShouldNotContain("SACK 50 KG (SACK-50-KG)"); // not a unit to choose for a new pack
        (await b.Client.GetStringAsync("/products/new?service=store")).ShouldNotContain("SACK-50-KG");
        var receive = Text(await b.Client.GetStringAsync("/stock/receive?service=store"));
        receive.ShouldContain("Broiler feed · SACK 25 KG · 000001");
        receive.ShouldContain("Broiler feed · SACK 50 KG · 000001");
    }

    /// <summary>The boxes of this name in the lines that are marked as wrong.</summary>
    private static List<string> Marked(string page, string name) =>
        Regex.Matches(page, "<tr class=\"line-wrong\">.*?</tr>", RegexOptions.Singleline)
            .SelectMany(r => Regex.Matches(r.Value, $"name=\"({Regex.Escape(name)}[^\"]*)\"").Select(m => m.Groups[1].Value)).ToList();

    [Fact]
    public async Task Every_form_of_a_service_offers_only_what_belongs_to_it()
    {
        var b = await SignedInAsync();

        // A name of the usual list that no product has is a store's; one the owner made belongs to whoever uses it first.
        await AddGroupAsync(b, "categories", "Canned goods");
        await AddGroupAsync(b, "brands", "Ligo");
        await AddGroupAsync(b, "brands", "Hopia Works");
        var empty = Text(await b.Client.GetStringAsync("/products/new?service=gadgets"));
        empty.ShouldNotContain(">Canned goods</option>");
        empty.ShouldContain("aria-label=\"New category\""); // its own small pop-up
        empty.ShouldNotContain("Or a new category");
        empty.ShouldContain(">Hopia Works</option>");

        var coffee = await AddInAsync(b, "store", "KOP-1", "Kopiko Brown", "Coffee sachets", "Kopiko");
        var rice = await AddInAsync(b, "food", "RIC-1", "Cooking rice", "Kitchen supplies", null);
        var laptop = await AddInAsync(b, "gadgets", "LAP-1", "Acer Aspire 5", "Laptops", "Acer");
        (string Service, Guid Id, string[] Own, string[] Others)[] services =
        [
            ("store", coffee, ["Kopiko Brown", "Coffee sachets"], ["Acer", "Laptops", "Cooking rice", "Kitchen supplies"]),
            ("food", rice, ["Cooking rice", "Kitchen supplies"], ["Acer", "Laptops", "Kopiko", "Coffee sachets", "Canned goods", "Ligo"]),
            ("gadgets", laptop, ["Acer Aspire 5", "Laptops"], ["Kopiko", "Coffee sachets", "Cooking rice", "Kitchen supplies", "Canned goods", "Ligo"]),
        ];
        foreach (var (service, id, own, others) in services)
        {
            string[] forms =
            [
                "/products?service=", "/products/new?service=", $"/products/{id}?service=", "/categories?service=", "/categories?show=all&service=", "/categories/new?service=",
                "/brands?service=", "/brands?show=all&service=", "/brands/new?service=", $"/stock?store={b.Main}&service=", "/stock/changes?service=",
                $"/stock/{b.Main}/{id}?service=", "/transfers?service=", $"/transfers/new?from={b.Main}&service=", "/sales?service=", "/reports?service=", "/profit?service=",
                .. service == "gadgets" ? ["/serials?service="] : Array.Empty<string>(),
            ];
            foreach (var form in forms)
            {
                using var answer = await b.Client.GetAsync(form + service);
                answer.StatusCode.ShouldBe(HttpStatusCode.OK, form + service);
                var page = Text(await answer.Content.ReadAsStringAsync());
                foreach (var other in others)
                {
                    page.ShouldNotContain(other, Case.Sensitive, form + service);
                }
            }

            var add = Text(await b.Client.GetStringAsync("/products/new?service=" + service));
            add.ShouldContain($">{own[1]}</option>");

            // The delivery offers its own items; the others are known only by barcode, to say where they belong.
            var delivery = Text(await b.Client.GetStringAsync("/stock/receive?service=" + service));
            var (list, rest) = (delivery.Split("<datalist id=\"items\">")[1].Split("</datalist>")[0], delivery.Split("<datalist id=\"elsewhere\">"));
            list.ShouldContain(own[0]);
            foreach (var other in others)
            {
                (rest[0] + rest[1].Split("</datalist>")[1]).ShouldNotContain(other, Case.Sensitive, "delivery in " + service);
            }
        }

        // Typed or scanned anyway, it is not received into the wrong service.
        var receive = await b.Client.GetStringAsync("/stock/receive?service=gadgets");
        var refused = await PostAsync(b.Client, "/stock/receive?service=gadgets", receive, new()
        {
            ["_handler"] = "receive", ["id"] = FormId().Match(receive).Groups[1].Value, ["service"] = "gadgets", ["store"] = b.Main.ToString(),
            ["item.0"] = "BAR-KOP-1", ["quantity.0"] = "5", ["cost.0"] = "9", ["paid"] = "full",
        });
        Text(await refused.Content.ReadAsStringAsync()).ShouldContain("Kopiko Brown is in Store, not in Computers & gadgets.");
        (await OnHandAsync(b, coffee, Domain.Catalog.BusinessArea.Gadgets)).ShouldBe(0);
    }
}
