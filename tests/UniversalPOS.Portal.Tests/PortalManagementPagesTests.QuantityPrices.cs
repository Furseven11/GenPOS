using System.Net;
using System.Text.RegularExpressions;
using UniversalPOS.Application.Catalog;

namespace UniversalPOS.Portal.Tests;

/// <summary>Quantity prices on the product pages (docs/SPRINT-36.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    [GeneratedRegex("name=\"break\\.shown\" value=\"([^\"]*)\"")]
    private static partial Regex ShownBreaks();

    [GeneratedRegex("name=\"version\" value=\"([^\"]+)\"")]
    private static partial Regex Version();

    [Fact]
    public async Task Owner_sets_changes_and_removes_quantity_prices()
    {
        var b = await SignedInAsync();
        var (kg, sack) = (SeedIds.For(b.Tenant, "unit:KG"), SeedIds.For(b.Tenant, "unit:SACK"));
        var page = await b.Client.GetStringAsync("/products/new?service=store");
        var product = Guid.Parse(FormId().Match(page).Groups[1].Value);
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "newproduct", ["id"] = product.ToString(), ["sku"] = "000001", ["name"] = "Hog grower feed", ["type"] = "Stock", ["unit"] = kg.ToString(),
            ["tax"] = SeedIds.For(b.Tenant, "tax:VAT-EXEMPT").ToString(), ["price"] = "46", [$"price.{b.Branch2}"] = "43",
            ["pack.unit.0"] = sack.ToString(), ["pack.holds.0"] = "50", ["pack.price.0"] = "2,150",
            ["break.unit.0"] = "", ["break.from.0"] = "10", ["break.price.0"] = "", ["break.unit.1"] = sack.ToString(), ["break.from.1"] = "5", ["break.price.1"] = "2,100",
            ["break.unit.2"] = "", ["break.from.2"] = "", ["break.price.2"] = "",
        };
        var refused = Text(await (await PostAsync(b.Client, "/products/new?service=store", page, fields)).Content.ReadAsStringAsync());
        refused.ShouldContain("Type both the quantity and the price");
        refused.ShouldContain("name=\"break.price.1\" class=\"input input--num\" inputmode=\"decimal\" value=\"2,100\""); // nothing typed is lost
        fields["break.price.0"] = "45";
        (await PostAsync(b.Client, "/products/new?service=store", page, fields)).StatusCode.ShouldBe(HttpStatusCode.Redirect);

        var path = $"/products/{product}";
        page = Text(await b.Client.GetStringAsync(path));
        page.ShouldContain("value=\"45.00\"");
        page.ShouldContain("value=\"2,100.00\"");
        page.ShouldContain("Town branch prices are lower: ₱43.00 per KG, so the ₱45.00 from 10 up is not used there"); // that branch is cheaper already
        Text(await b.Client.GetStringAsync("/products")).ShouldContain("<span>10+ KG ₱45.00</span><span>5+ SACK ₱2,100.00</span>");

        Dictionary<string, string> Edit(string html, params (string Unit, string From, string Price)[] lines)
        {
            var f = new Dictionary<string, string>
            {
                ["_handler"] = "product", ["version"] = Version().Match(html).Groups[1].Value, ["name"] = "Hog grower feed", ["active"] = "true",
                ["break.shown"] = ShownBreaks().Match(html).Groups[1].Value,
            };
            for (var i = 0; i < lines.Length; i++)
            {
                (f[$"break.unit.{i}"], f[$"break.from.{i}"], f[$"break.price.{i}"]) = lines[i];
            }

            return f;
        }

        // Dearer than the normal price: refused, and the lines stay as typed.
        var dear = Text(await (await PostAsync(b.Client, path, page, Edit(page, (kg.ToString(), "10", "47")))).Content.ReadAsStringAsync());
        dear.ShouldContain("10 KG and up at ₱47.00 is not lower than the normal price of ₱46.00");
        dear.ShouldContain("value=\"47\"");

        var saved = Text(await (await PostAsync(b.Client, path, page, Edit(page, (kg.ToString(), "10", "44.50"), (kg.ToString(), "1,000", "42"), (sack.ToString(), "", ""))))
            .Content.ReadAsStringAsync());
        saved.ShouldContain("Saved.");
        var list = Text(await b.Client.GetStringAsync("/products"));
        list.ShouldContain("<span>10+ KG ₱44.50</span><span>1,000+ KG ₱42.00</span>");
        list.ShouldNotContain("SACK ₱2,100.00");

        // A bundle: the price of all of it together (docs/SPRINT-50.md). The form shows it again as a bundle.
        page = Text(await b.Client.GetStringAsync(path));
        var bundle = Edit(page, (kg.ToString(), "25", "1,020"), (kg.ToString(), "50", "2,030"));
        (bundle["break.kind.0"], bundle["break.kind.1"]) = ("bundle", "bundle");
        Text(await (await PostAsync(b.Client, path, page, bundle)).Content.ReadAsStringAsync()).ShouldContain("Saved.");
        Text(await b.Client.GetStringAsync("/products")).ShouldContain("<span>25 KG for ₱1,020.00</span><span>50 KG for ₱2,030.00</span>");
        page = Text(await b.Client.GetStringAsync(path));
        ShownBreaks().Match(page).Groups[1].Value.ShouldBe($"{kg}|25|1020|bundle;{kg}|50|2030|bundle");
        Regex.Count(page, "value=\"bundle\" selected").ShouldBe(2);

        await using var db = factory.OpenAll();
        db.MasterRecords.Count(m => m.TenantId == b.Tenant && m.Kind == "price_breaks").ShouldBe(5); // two when added, one more for each unit, one for the bundles; nothing changed in place
    }
}
