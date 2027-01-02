using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Admin.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>QR orders of each branch and its posters, through the real pages (docs/SPRINT-48.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    [GeneratedRegex("qr-orders/[0-9a-f-]{36}/([0-9a-f-]{36})/print")]
    private static partial Regex PrintLink();

    [GeneratedRegex("Link ends in ([0-9A-Za-z]{5})<br")]
    private static partial Regex Ending();

    private async Task AppIsAsync(Guid device, string version)
    {
        await using var db = factory.OpenAll();
        await db.Devices.Where(d => d.Id == device).ExecuteUpdateAsync(s => s.SetProperty(d => d.AppVersion, version));
    }

    private static async Task<HttpResponseMessage> SwitchOnAsync(Business b, params (string Name, string Value)[] changes)
    {
        var url = $"/qr-orders?edit={b.Main}";
        var page = await b.Client.GetStringAsync(url);
        var fields = Fields(page, "qr-orders");
        foreach (var (name, value) in changes)
        {
            fields[name] = value;
        }

        return await PostAsync(b.Client, url, page, fields);
    }

    private static async Task<HttpResponseMessage> AddPosterAsync(Business b, string name, Guid? id = null)
    {
        var url = $"/qr-orders/{b.Main}?add=1";
        return await PostAsync(b.Client, url, await b.Client.GetStringAsync(url),
            new() { ["_handler"] = "add-poster", ["id"] = (id ?? Guid.CreateVersion7()).ToString(), ["name"] = name });
    }

    [Fact]
    public async Task Owner_switches_QR_orders_on_for_a_branch_and_prints_and_stops_a_poster()
    {
        var b = await SignedInAsync();
        var list = await b.Client.GetStringAsync("/qr-orders");
        Text(list).ShouldContain("Turn it on first");
        list.ShouldContain("href=\"qr-orders\""); // in the Store's menu

        // A counter with an older app can't get the orders, and customers need a way to ask.
        Text(await (await SwitchOnAsync(b, ("enabled", "true"), ("counter", b.Device.ToString()), ("phone", "0917 000 0000"))).Content.ReadAsStringAsync()).ShouldContain("Update the app on Counter 1");
        await AppIsAsync(b.Device, "0.49.0");
        var refused = await SwitchOnAsync(b, ("enabled", "true"), ("counter", b.Device.ToString()), ("hold", "120"));
        refused.StatusCode.ShouldBe(HttpStatusCode.OK);
        var again = await refused.Content.ReadAsStringAsync();
        again.ShouldContain("alert--error");
        again.ShouldContain("<option value=\"120\" selected"); // what was typed stays

        var saved = await SwitchOnAsync(b, ("enabled", "true"), ("listed", "true"), ("counter", b.Device.ToString()), ("phone", "0917 000 0000"), ("hold", "120"));
        saved.StatusCode.ShouldBe(HttpStatusCode.Found);
        list = Text(await b.Client.GetStringAsync(saved.Headers.Location!.ToString()));
        list.ShouldContain("Taking orders");
        list.ShouldContain("Counter 1");

        (await AddPosterAsync(b, "Door")).StatusCode.ShouldBe(HttpStatusCode.Found);
        (await AddPosterAsync(b, "Counter")).StatusCode.ShouldBe(HttpStatusCode.Found);
        var posters = await b.Client.GetStringAsync($"/qr-orders/{b.Main}");
        var ending = Ending().Match(posters).Groups[1].Value;
        PrintLink().Count(posters).ShouldBe(2);
        var print = PrintLink().Match(posters);
        var paper = await b.Client.GetStringAsync("/" + print.Value);
        Text(paper).ShouldContain($"Poster: ");
        paper.ShouldContain(ending);
        paper.ShouldContain("order.test.example");
        paper.ShouldContain("<svg");
        paper.ShouldNotContain("/s/"); // only the address is printed, never the whole link
        paper.ShouldNotContain("class=\"sidebar");

        // Switching off stops it and its print page.
        var one = Guid.Parse(print.Groups[1].Value);
        var off = await PostAsync(b.Client, $"/qr-orders/{b.Main}", posters, new() { ["_handler"] = $"switch-{one}", ["on"] = "" });
        off.StatusCode.ShouldBe(HttpStatusCode.Found);
        posters = await b.Client.GetStringAsync($"/qr-orders/{b.Main}");
        Text(posters).ShouldContain("Turned off");
        PrintLink().Count(posters).ShouldBe(1);
        (await b.Client.GetStringAsync("/" + print.Value)).ShouldNotContain("poster-code");
        Text(await b.Client.GetStringAsync($"/qr-orders?edit={b.Main}")).ShouldContain("1 working, 1 turned off");
    }

    [Fact]
    public async Task Another_business_can_not_open_or_change_the_posters()
    {
        var mine = await SignedInAsync();
        var other = await SignedInAsync();
        await AppIsAsync(mine.Device, "0.49.0");
        (await SwitchOnAsync(mine, ("enabled", "true"), ("counter", mine.Device.ToString()), ("email", "store@example.com"))).StatusCode.ShouldBe(HttpStatusCode.Found);
        (await AddPosterAsync(mine, "Door")).StatusCode.ShouldBe(HttpStatusCode.Found);
        var print = PrintLink().Match(await mine.Client.GetStringAsync($"/qr-orders/{mine.Main}"));

        Text(await other.Client.GetStringAsync($"/qr-orders/{mine.Main}")).ShouldContain("Branch not found");
        (await other.Client.GetStringAsync("/" + print.Value)).ShouldNotContain("poster-code");
        (await other.Client.GetStringAsync($"/qr-orders?edit={mine.Main}")).ShouldNotContain("<dialog class=\"popup\"");

        // Their own page's form, sent to the address of my branch.
        var page = await other.Client.GetStringAsync($"/qr-orders/{other.Main}?add=1");
        (await PostAsync(other.Client, $"/qr-orders/{mine.Main}?add=1", page, new() { ["_handler"] = "add-poster", ["id"] = Guid.CreateVersion7().ToString(), ["name"] = "Fake" }))
            .StatusCode.ShouldNotBe(HttpStatusCode.Found);
        PrintLink().Count(await mine.Client.GetStringAsync($"/qr-orders/{mine.Main}")).ShouldBe(1);
    }

    [Theory]
    [InlineData("order.test.example", true, true)]
    [InlineData("order.test.example", false, false)] // no robot check = no orders
    [InlineData("", true, false)]
    public void Posters_are_printed_only_when_the_server_can_take_orders(string host, bool robotCheck, bool ready) =>
        new OrderAddress(host, robotCheck).IsReady.ShouldBe(ready);
}
