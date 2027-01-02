using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Portal.Tests;

/// <summary>Expiration dates on the owner portal (docs/SPRINT-51.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    [Fact]
    public async Task Owner_receives_goods_with_a_date_and_takes_the_expired_ones_out()
    {
        var b = await SignedInAsync();
        var pc = SeedIds.For(b.Tenant, "unit:PC");
        var page = await b.Client.GetStringAsync("/products/new?service=store");
        var product = Guid.Parse(FormId().Match(page).Groups[1].Value);
        (await PostAsync(b.Client, "/products/new?service=store", page, new()
        {
            ["_handler"] = "newproduct", ["id"] = product.ToString(), ["sku"] = "000214", ["name"] = "Dewormer tablet", ["type"] = "Stock", ["unit"] = pc.ToString(),
            ["tax"] = SeedIds.For(b.Tenant, "tax:VAT-EXEMPT").ToString(), ["price"] = "65", [$"open.{b.Main}"] = "8", [$"cost.{b.Main}"] = "50",
        })).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        const string label = "Dewormer tablet · PC · 000214";

        // A date that has passed is refused; nothing typed is lost; "Finish later" keeps the dates too.
        page = await b.Client.GetStringAsync($"/stock/receive?store={b.Main}&service=store");
        page.ShouldContain("Expires (optional)");
        (await b.Client.GetStringAsync("/stock/receive?service=gadgets")).ShouldNotContain("Expires (optional)");
        var form = FormId().Match(page).Groups[1].Value;
        Dictionary<string, string> Delivery(DateOnly first) => new()
        {
            ["_handler"] = "receive", ["id"] = form, ["page"] = Guid.CreateVersion7().ToString(), ["store"] = b.Main.ToString(), ["service"] = "store", ["item.0"] = label,
            ["quantity.0"] = "6", ["cost.0"] = "50", ["expires.0"] = $"{first:yyyy-MM-dd}", ["item.1"] = label, ["quantity.1"] = "10", ["cost.1"] = "50", ["expires.1"] = $"{today.AddDays(400):yyyy-MM-dd}",
        };
        var refused = Text(await (await PostAsync(b.Client, "/stock/receive?service=store", page, Delivery(today))).Content.ReadAsStringAsync());
        refused.ShouldContain("is not in the future");
        refused.ShouldContain($"value=\"{today.AddDays(400):yyyy-MM-dd}\"");
        (await PostAsync(b.Client, "/stock/receive?service=store", page, new(Delivery(today.AddDays(13))) { ["later"] = "1" })).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var kept = await b.Client.GetStringAsync($"/stock/receive?draft={form}&service=store");
        kept.ShouldContain($"value=\"{today.AddDays(13):yyyy-MM-dd}\"");
        await SaveAsync("expiry-receive", kept);
        var done = await PostAsync(b.Client, "/stock/receive?service=store", kept, new(Delivery(today.AddDays(13))) { ["basis"] = Regex.Match(kept, "name=\"basis\" value=\"([^\"]+)\"").Groups[1].Value });
        done.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        Text(await b.Client.GetStringAsync($"/stock/changes/{form}")).ShouldContain($"Expires {today.AddDays(13):MMM d, yyyy}");

        // Listed with the days that are left, and counted on the tab of the stock list.
        Text(await b.Client.GetStringAsync($"/stock?store={b.Main}&service=store")).ShouldContain("Expiring soon · 1");
        var list = Text(await b.Client.GetStringAsync($"/stock/expiring?store={b.Main}&service=store"));
        list.ShouldContain("13 days left");
        list.ShouldContain("May still be on the shelf");
        list.ShouldNotContain("400 days left");

        // The warning can be shorter.
        Text(await (await PostAsync(b.Client, "/stock/expiring?service=store", list, new() { ["_handler"] = "days", ["at"] = b.Main.ToString(), ["days"] = "5" })).Content.ReadAsStringAsync())
            .ShouldContain("Nothing expires at Main store in the next 5 days.");
        list = Text(await (await PostAsync(b.Client, "/stock/expiring?service=store", list, new() { ["_handler"] = "days", ["at"] = b.Main.ToString(), ["days"] = "30" })).Content.ReadAsStringAsync());
        list.ShouldContain("now warn 30 days before");

        // Goods that were there already get a date on the item's page; also one that has passed.
        var item = $"/stock/{b.Main}/{product}?service=store";
        var detail = Text(await b.Client.GetStringAsync(item));
        detail.ShouldContain("No date yet");
        Text(await (await PostAsync(b.Client, item, detail, new() { ["_handler"] = "adddate", ["datequantity"] = "9", ["dateexpires"] = $"{today.AddDays(-1):yyyy-MM-dd}" })).Content.ReadAsStringAsync())
            .ShouldContain("Only 8");
        detail = Text(await (await PostAsync(b.Client, item, detail, new() { ["_handler"] = "adddate", ["datequantity"] = "3", ["dateexpires"] = $"{today.AddDays(-1):yyyy-MM-dd}" })).Content.ReadAsStringAsync());
        detail.ShouldContain("Expiration date saved.");
        await SaveAsync("expiry-item", detail);
        list = Text(await b.Client.GetStringAsync($"/stock/expiring?store={b.Main}&service=store"));
        list.ShouldContain("Expired");
        await SaveAsync("expiry-list", list);

        // Found 2 of the 3: they leave the stock with the reason Expired, and the date is off the list.
        var outPath = Regex.Match(list, $"stock/expiring/{b.Main}/[0-9a-f-]{{36}}").Value;
        var take = Text(await b.Client.GetStringAsync("/" + outPath));
        await SaveAsync("expiry-out", take);
        var fields = new Dictionary<string, string> { ["_handler"] = "takeout", ["id"] = FormId().Match(take).Groups[1].Value, ["found"] = "2" };
        Text(await (await PostAsync(b.Client, "/" + outPath, take, fields)).Content.ReadAsStringAsync()).ShouldContain("2 PC of Dewormer tablet taken out. Saved as WEB-");
        Text(await (await PostAsync(b.Client, "/" + outPath, take, fields)).Content.ReadAsStringAsync()).ShouldContain("no longer on the list");
        await using (var db = factory.OpenAll())
        {
            (await db.Set<CloudStockBalanceRecord>().AsNoTracking().Where(x => x.TenantId == b.Tenant && x.ProductId == product).SumAsync(x => x.OnHand)).ShouldBe(22m);
            (await db.StockExpiries.AsNoTracking().CountAsync(x => x.TenantId == b.Tenant && x.ClosedAt == null)).ShouldBe(2);
        }

        // A wrong date comes off without a change of the stock; another business finds nothing.
        list = Text(await b.Client.GetStringAsync($"/stock/expiring?store={b.Main}&service=store"));
        list.ShouldNotContain(">Expired<");
        outPath = Regex.Match(list, $"stock/expiring/{b.Main}/[0-9a-f-]{{36}}").Value;
        var other = await SignedInAsync();
        Text(await other.Client.GetStringAsync("/" + outPath)).ShouldContain("no longer on the list");
        take = Text(await b.Client.GetStringAsync("/" + outPath));
        Text(await (await PostAsync(b.Client, "/" + outPath, take, new() { ["_handler"] = "removedate" })).Content.ReadAsStringAsync()).ShouldContain("Date removed.");
        Text(await b.Client.GetStringAsync(item)).ShouldContain("22 PC");

        // Cancelling the delivery takes its other date along.
        var change = await b.Client.GetStringAsync($"/stock/changes/{form}");
        Text(await (await PostAsync(b.Client, $"/stock/changes/{form}", change, new() { ["_handler"] = "cancel", ["sure"] = "yes" })).Content.ReadAsStringAsync()).ShouldContain("Cancelled by WEB-");
        await using (var db = factory.OpenAll())
        {
            (await db.StockExpiries.AsNoTracking().CountAsync(x => x.TenantId == b.Tenant && x.ClosedAt == null)).ShouldBe(0);
        }
    }
}
