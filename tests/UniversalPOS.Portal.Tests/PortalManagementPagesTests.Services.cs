using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Portal.Tests;

/// <summary>Every service with its own modules, stock and prices, through the real pages (docs/SPRINT-39.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    /// <summary>Adds an item while the owner is in the Store, also used in the Carinderia: price 20, 40 pieces in stock.</summary>
    private static async Task<Guid> AddCokeAsync(Business b)
    {
        var page = await b.Client.GetStringAsync("/products/new?service=store");
        Text(page).ShouldContain("Also used in");
        page.ShouldNotContain("name=\"area\" value=\"Store\" checked"); // the service it is opened in needs no tick
        var id = Guid.Parse(FormId().Match(page).Groups[1].Value);
        var added = await PostAsync(b.Client, "/products/new?service=store", page, new()
        {
            ["_handler"] = "newproduct", ["id"] = id.ToString(), ["sku"] = "COKE-1", ["name"] = "Coke 290 ml", ["type"] = "Stock",
            ["unit"] = SeedIds.For(b.Tenant, "unit:PC").ToString(), ["tax"] = SeedIds.For(b.Tenant, "tax:VAT").ToString(), ["newCategory"] = "Drinks",
            ["price"] = "20", ["area"] = "Carinderia", [$"open.{b.Main}"] = "40", [$"cost.{b.Main}"] = "15",
        });
        added.StatusCode.ShouldBe(HttpStatusCode.Redirect, Text(await added.Content.ReadAsStringAsync()));
        added.Headers.Location!.ToString().ShouldContain("service=store"); // the owner stays in the Store
        return id;
    }

    /// <summary>The stock of one item in one service of the main branch.</summary>
    private async Task<decimal> OnHandAsync(Business b, Guid product, BusinessArea area)
    {
        await using var db = factory.OpenAll();
        return await db.StockBalances.Where(x => x.BranchId == b.Main && x.ProductId == product && x.Area == area).Select(x => x.OnHand).SingleOrDefaultAsync();
    }

    [Fact]
    public async Task Each_service_has_its_own_stock_and_goods_move_by_a_transfer()
    {
        var b = await SignedInAsync();
        var coke = await AddCokeAsync(b);

        // The carinderia lists it with nothing in stock and says where it is.
        Text(await b.Client.GetStringAsync("/products?service=food")).ShouldContain("Coke 290 ml");
        Text(await b.Client.GetStringAsync("/products?service=fastfood")).ShouldNotContain("Coke 290 ml");
        var stock = Text(await b.Client.GetStringAsync($"/stock?service=food&store={b.Main}"));
        stock.ShouldContain("In other services");
        stock.ShouldMatch("Store[^<]* 40 PC");
        (await OnHandAsync(b, coke, BusinessArea.Carinderia)).ShouldBe(0m);

        // More than the Store has can't be moved, and nothing typed is lost.
        var path = $"/transfers/new?service=store&from={b.Main}";
        var page = await b.Client.GetStringAsync(path);
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "transfer", ["id"] = FormId().Match(page).Groups[1].Value, ["from"] = b.Main.ToString(), ["service"] = "store", ["kind"] = "service",
            ["toservice"] = "food", ["notes"] = "For the lunch crowd", ["item.0"] = "Coke 290 ml · PC · COKE-1", ["quantity.0"] = "41",
        };
        var refused = Text(await (await PostAsync(b.Client, path, page, fields)).Content.ReadAsStringAsync());
        refused.ShouldContain("only 40 in stock now");
        refused.ShouldContain("value=\"For the lunch crowd\"");
        (await OnHandAsync(b, coke, BusinessArea.Store)).ShouldBe(40m);

        // Twelve go to the carinderia at once; sending the same form again does not move them twice.
        fields["quantity.0"] = "12";
        for (var i = 0; i < 2; i++)
        {
            var sent = await PostAsync(b.Client, path, page, fields);
            sent.StatusCode.ShouldBe(HttpStatusCode.Redirect, Text(await sent.Content.ReadAsStringAsync()));
        }

        (await OnHandAsync(b, coke, BusinessArea.Store)).ShouldBe(28m);
        (await OnHandAsync(b, coke, BusinessArea.Carinderia)).ShouldBe(12m);
        Text(await b.Client.GetStringAsync("/transfers?service=food")).ShouldContain("WEB-");

        // A delivery for the carinderia adds to the carinderia only, and its cost is its own.
        page = await b.Client.GetStringAsync("/stock/receive?service=food");
        var got = await PostAsync(b.Client, "/stock/receive?service=food", page, new()
        {
            ["_handler"] = "receive", ["id"] = FormId().Match(page).Groups[1].Value, ["service"] = "food", ["store"] = b.Main.ToString(),
            ["supplier"] = "Softdrinks dealer", ["item.0"] = "Coke 290 ml · PC · COKE-1", ["quantity.0"] = "12", ["cost.0"] = "17", ["paid"] = "full",
        });
        got.StatusCode.ShouldBe(HttpStatusCode.Redirect, Text(await got.Content.ReadAsStringAsync()));
        (await OnHandAsync(b, coke, BusinessArea.Store)).ShouldBe(28m);
        (await OnHandAsync(b, coke, BusinessArea.Carinderia)).ShouldBe(24m);
        await using (var db = factory.OpenAll())
        {
            var costs = await db.StockBalances.Where(x => x.ProductId == coke).ToDictionaryAsync(x => x.Area, x => x.AverageCost);
            (costs[BusinessArea.Store], costs[BusinessArea.Carinderia]).ShouldBe((15m, 16m));
        }

        // The whole business still sees all of it as one item.
        Text(await b.Client.GetStringAsync($"/stock?store={b.Main}")).ShouldMatch("52");

        // While the carinderia has some, it can't be unticked there.
        var item = $"/products/{coke}?service=store";
        page = await b.Client.GetStringAsync(item);
        var kept = await EditAsync(b, item, page, "20", BusinessArea.Store);
        Text(await kept.Content.ReadAsStringAsync()).ShouldContain("Carinderia still has 24");
    }

    [Fact]
    public async Task A_price_belongs_to_the_service_it_is_set_in()
    {
        var b = await SignedInAsync();
        var coke = await AddCokeAsync(b);

        // The carinderia uses the first price until it gets its own.
        var food = $"/products/{coke}?service=food";
        var page = await b.Client.GetStringAsync(food);
        Text(page).ShouldContain("Prices in Carinderia");
        Text(page).ShouldContain("has no price of its own yet");
        var saved = await EditAsync(b, food, page, "25", BusinessArea.Store, BusinessArea.Carinderia);
        Text(await saved.Content.ReadAsStringAsync()).ShouldContain("alert--ok");

        page = await b.Client.GetStringAsync(food);
        PriceOf(page).ShouldBe("25.00");
        Text(page).ShouldContain("These prices are only for Carinderia");
        var store = $"/products/{coke}?service=store";
        page = await b.Client.GetStringAsync(store);
        PriceOf(page).ShouldBe("20.00");

        // A new price in the Store leaves the carinderia's alone.
        await EditAsync(b, store, page, "22", BusinessArea.Store, BusinessArea.Carinderia);
        PriceOf(await b.Client.GetStringAsync(store)).ShouldBe("22.00");
        PriceOf(await b.Client.GetStringAsync(food)).ShouldBe("25.00");
        Text(await b.Client.GetStringAsync("/products?service=store")).ShouldContain("₱22.00");
        Text(await b.Client.GetStringAsync("/products?service=food")).ShouldContain("₱25.00");
    }

    [Fact]
    public async Task The_products_list_shows_the_average_cost_beside_the_price()
    {
        var b = await SignedInAsync();
        var coke = await AddCokeAsync(b); // 40 in the Store at 15
        async Task<string> RowAsync(string service) =>
            Regex.Match(Text(await b.Client.GetStringAsync("/products" + service)), $"<tr data-row=\"{coke}\".*?</tr>", RegexOptions.Singleline).Value;
        (await RowAsync("?service=store")).ShouldContain("<td class=\"num wide\">₱15.00 / PC</td>");
        (await RowAsync("?service=food")).ShouldContain("₱15.00 / PC"); // none of its own yet

        await using (var db = factory.OpenAll())
        {
            void Balance(Guid branch, BusinessArea area, decimal onHand, decimal cost) => db.StockBalances.Add(new CloudStockBalanceRecord
            {
                TenantId = b.Tenant, BranchId = branch, ProductId = coke, Area = area, OnHand = onHand, AverageCost = cost, MovementCount = 1,
            });
            Balance(b.Branch2, BusinessArea.Store, 10, 20);
            Balance(b.Branch2, BusinessArea.Carinderia, -2, 18); // sold below zero: the last known cost
            db.Products.Add(new CloudProductRecord { Id = Guid.CreateVersion7(), TenantId = b.Tenant, Sku = "NOCOST", Name = "Never received", Type = "Stock", IsActive = true, RowVersion = 1 });
            await db.SaveChangesAsync();
        }

        (await RowAsync("?service=store")).ShouldContain("₱16.00 / PC"); // (40 x 15 + 10 x 20) / 50
        (await RowAsync("?service=food")).ShouldContain("₱18.00 / PC");
        (await RowAsync(string.Empty)).ShouldContain("₱16.00 / PC");
        var list = Text(await b.Client.GetStringAsync("/products"));
        Regex.Match(list, "Never received.*?</tr>", RegexOptions.Singleline).Value.ShouldContain("<td class=\"num wide\">—</td>");
    }

    [Fact]
    public async Task The_menu_and_lists_of_a_service_hold_only_its_own()
    {
        var b = await SignedInAsync();
        var coke = await AddCokeAsync(b);

        var page = Text(await b.Client.GetStringAsync("/products?service=food"));
        var menu = Regex.Match(page, "<details class=\"nav-service\"[^>]* open.*?</details>", RegexOptions.Singleline).Value;
        foreach (var tool in new[] { "products", "categories", "stock/receive", "stock", "transfers", "sales" })
        {
            menu.ShouldMatch($"href=\"{tool}\\?(tab=\\w+&)?service=food\""); // every module, inside this service
            (await b.Client.GetAsync($"/{tool}?service=food")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        menu.ShouldContain("href=\"reports?tab=food\"");
        // A category made in a service shows there only; the ones its items use show too.
        page = await b.Client.GetStringAsync("/categories/new?service=food");
        var made = await PostAsync(b.Client, "/categories/new?service=food", page, new()
        {
            ["_handler"] = "group", ["id"] = FormId().Match(page).Groups[1].Value, ["version"] = "0", ["name"] = "Ulam", ["active"] = "true",
        });
        made.StatusCode.ShouldBe(HttpStatusCode.Redirect, Text(await made.Content.ReadAsStringAsync()));
        var here = Text(await b.Client.GetStringAsync("/categories?service=food"));
        here.ShouldContain("Ulam<");
        here.ShouldContain("Drinks");
        var there = Text(await b.Client.GetStringAsync("/categories?service=store"));
        there.ShouldContain("Drinks");
        there.ShouldNotContain("Ulam<");

        // Sales: each service shows its own part, the whole business shows both.
        await using (var db = factory.OpenAll())
        {
            var now = DateTimeOffset.UtcNow;
            void Sale(string number, string type, decimal net)
            {
                var id = Guid.CreateVersion7();
                db.Sales.Add(new CloudSaleRecord
                {
                    Id = id, TenantId = b.Tenant, BranchId = b.Main, DeviceId = b.Device, Number = number, OccurredAt = now.AddSeconds(-5), Total = net, LineCount = 1,
                    InboxEventId = Guid.CreateVersion7(), OrderType = type,
                });
                db.SaleLines.Add(new CloudSaleLineRecord { TenantId = b.Tenant, SaleId = id, LineNumber = 1, ProductId = coke, Sku = "COKE-1", Name = "Coke 290 ml", Quantity = 1, Net = net });
            }

            Sale("STORE-1", "None", 20);
            Sale("ULAM-1", "DineIn", 25);
            await db.SaveChangesAsync();
        }

        page = Text(await b.Client.GetStringAsync("/sales?service=store"));
        page.ShouldContain("STORE-1");
        page.ShouldNotContain("ULAM-1");
        page = Text(await b.Client.GetStringAsync("/sales?service=food"));
        page.ShouldContain("ULAM-1");
        page.ShouldNotContain("STORE-1");
        page = Text(await b.Client.GetStringAsync("/sales"));
        page.ShouldContain("STORE-1");
        page.ShouldContain("ULAM-1");
        page.ShouldContain("₱45.00");
    }

    private static string PriceOf(string page) => Regex.Match(page, "name=\"price\\.[^\"]+\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;

    /// <summary>The edit form as it is, with another first price and these ticks.</summary>
    private static async Task<HttpResponseMessage> EditAsync(Business b, string path, string page, string price, params BusinessArea[] ticks)
    {
        string Value(string name) => WebUtility.HtmlDecode(Regex.Match(page, $"name=\"{name}\"[^>]*value=\"([^\"]*)\"").Groups[1].Value);
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "product", ["version"] = Value("version"), ["name"] = Value("name"), ["sku"] = Value("sku"), ["areas"] = "shown", ["active"] = "true",
            [Regex.Match(page, "name=\"(price\\.[^\"]+)\"").Groups[1].Value] = price,
        };
        foreach (var select in new[] { "tax", "category" })
        {
            fields[select] = Regex.Match(Regex.Match(page, $"<select name=\"{select}\".*?</select>", RegexOptions.Singleline).Value, "value=\"([^\"]*)\"[^>]* selected").Groups[1].Value;
        }

        fields["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value;
        using var content = new FormUrlEncodedContent(fields.Concat(ticks.Select(t => new KeyValuePair<string, string>("area", t.ToString()))));
        return await b.Client.PostAsync(path, content);
    }
}
