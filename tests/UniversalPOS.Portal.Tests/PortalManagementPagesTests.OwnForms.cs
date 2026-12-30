using System.Net;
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
