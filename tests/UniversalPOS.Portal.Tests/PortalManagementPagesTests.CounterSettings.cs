using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Portal.Tests;

/// <summary>The settings of each counter, through the real pages (docs/SPRINT-40.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    private static readonly CounterSettings Sent = new(
        new CounterPrinter(CounterPrinterConnection.Bluetooth, null, 9100, "POS-58", 58, false), new CounterSignIn(SignInStyle.UserTiles, 5, 5, 6, 60, 1500),
        new CounterCash(true, true, true, 1000m, 50m), new CounterSelling(10m, "Thank you!"), new CounterFood(OrderType.DineIn, true, false),
        new CounterFastFood(10, false), new CounterGadgets(7, 7, "Ask first.", true));

    /// <summary>What the counter's app would have sent.</summary>
    private async Task CounterSendsAsync(Guid tenant, params Guid[] devices)
    {
        await using var db = factory.OpenAll();
        foreach (var id in devices)
        {
            db.MasterRecords.Add(new CloudMasterRecord
            {
                TenantId = tenant, Kind = "counter_settings", Id = id, RowVersion = 1, UpdatedAt = DateTimeOffset.UtcNow, Origin = "device",
                Payload = JsonSerializer.Serialize(new { id, tenantId = tenant, settings = Sent, rowVersion = 1, counterVersion = 1 }, Web),
            });
        }

        await db.SaveChangesAsync();
    }

    private async Task<Guid> SecondCounterAsync(Business b)
    {
        await using var db = factory.OpenAll();
        var device = new Device(Guid.CreateVersion7(), await db.Branches.SingleAsync(x => x.Id == b.Branch2), "Town counter", DevicePlatform.Android, "0.43.0", DateTimeOffset.UtcNow);
        db.Add(device);
        await db.SaveChangesAsync();
        return device.Id;
    }

    private static async Task<HttpResponseMessage> SetAsync(HttpClient client, string url, params (string Name, string? Value)[] changes)
    {
        var page = await client.GetStringAsync(url);
        var fields = Fields(page, "counter-settings");
        foreach (var (name, value) in changes)
        {
            if (value is null)
            {
                fields.Remove(name).ShouldBeTrue();
            }
            else
            {
                fields[name] = value;
            }
        }

        return await PostAsync(client, url, page, fields);
    }

    private async Task<CounterSettings> StoredAsync(Guid device)
    {
        await using var db = factory.OpenAll();
        var json = await db.MasterRecords.Where(m => m.Kind == "counter_settings" && m.Id == device).Select(m => m.Payload).SingleAsync();
        return JsonDocument.Parse(json).RootElement.GetProperty("settings").Deserialize<CounterSettings>(Web)!;
    }

    [Fact]
    public async Task Owner_changes_the_settings_of_one_counter_and_the_same_for_another()
    {
        var b = await SignedInAsync();
        Text(await b.Client.GetStringAsync("/settings")).ShouldContain("Counter 1: update the app to 0.43.0 or later");
        Text(await b.Client.GetStringAsync($"/settings/{b.Device}")).ShouldContain("Update the app on Counter 1 to 0.43.0 or later");
        var town = await SecondCounterAsync(b);
        Text(await b.Client.GetStringAsync($"/settings/{town}")).ShouldContain("has not sent its settings yet");
        await CounterSendsAsync(b.Tenant, b.Device, town);

        var list = await b.Client.GetStringAsync("/settings");
        Text(list).ShouldContain("Bluetooth, POS-58");
        Text(list).ShouldContain("After 5 minutes");
        list.ShouldContain($"href=\"settings/{town}\"");
        var one = $"/settings/{b.Device}";
        var page = await b.Client.GetStringAsync(one);
        page.ShouldContain("href=\"settings\"");
        page.ShouldNotContain("<dialog class=\"popup\"");
        Text(await b.Client.GetStringAsync(one + "?edit=Nothing.x")).ShouldNotContain("<dialog class=\"popup\"");

        // The setting that was opened is ready to type in; a mistake keeps what was typed.
        (await b.Client.GetStringAsync(one + "?edit=SignIn.lock")).ShouldMatch("<input name=\"lock\"[^>]* data-popup-first");
        var refused = await SetAsync(b.Client, one + "?edit=SignIn.lock", ("lock", "90"));
        refused.StatusCode.ShouldBe(HttpStatusCode.OK);
        var again = Text(await refused.Content.ReadAsStringAsync());
        again.ShouldContain("role=\"alert\"");
        again.ShouldContain("value=\"90\"");
        Text(await (await SetAsync(b.Client, one + "?edit=SignIn.lock", ("lock", "two"))).Content.ReadAsStringAsync()).ShouldContain("Type the minutes as a whole number.");

        var saved = await SetAsync(b.Client, one + "?edit=SignIn.lock", ("lock", "15"), ("style", "Username"), ("pause", "0"), ("also", town.ToString()));
        saved.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        page = Text(await b.Client.GetStringAsync("/" + saved.Headers.Location!.ToString().Split("/", 4).Last()));
        page.ShouldContain("Online counters have it within moments.");
        page.ShouldContain("After 15 minutes");
        page.ShouldContain("Your last change is saved. Counter 1 takes it when it is online.");
        foreach (var id in new[] { b.Device, town })
        {
            (await StoredAsync(id)).ShouldBe(Sent with { SignIn = new CounterSignIn(SignInStyle.Username, 15, 5, 6, 60, 0) });
        }

        // The Bluetooth printer stays, a network printer can be set, and the drawer switch goes off again.
        (await SetAsync(b.Client, one + "?edit=Printer.paper", ("paper", "80"), ("drawer", "true"))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await StoredAsync(b.Device)).Printer.ShouldBe(new CounterPrinter(CounterPrinterConnection.Bluetooth, null, 9100, "POS-58", 80, true));
        Text(await (await SetAsync(b.Client, one + "?edit=Printer.connection", ("connection", "Network"))).Content.ReadAsStringAsync()).ShouldContain("Type the printer's address");
        (await SetAsync(b.Client, one + "?edit=Printer.connection", ("connection", "Network"), ("host", "192.168.1.50"), ("drawer", null))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await StoredAsync(b.Device)).Printer.ShouldBe(new CounterPrinter(CounterPrinterConnection.Network, "192.168.1.50", 9100, null, 80, false));
        (await b.Client.GetStringAsync(one + "?edit=Printer.connection")).ShouldNotContain("Same for these counters");

        (await SetAsync(b.Client, one + "?edit=Cash.fund", ("fund", "2,500.50"), ("blind", null))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await StoredAsync(b.Device)).Cash.ShouldBe(new CounterCash(true, true, false, 2500.50m, 50m));
        (await StoredAsync(town)).Cash.ShouldBe(Sent.Cash);
    }

    [Fact]
    public async Task Each_service_has_its_own_settings_and_nobody_reaches_another_business()
    {
        var b = await SignedInAsync();
        await CounterSendsAsync(b.Tenant, b.Device);
        var food = await b.Client.GetStringAsync("/settings?service=food");
        Text(food).ShouldContain("How each counter works in Carinderia.");
        food.ShouldContain("href=\"settings?service=food\"");
        food.ShouldContain("href=\"settings?service=gadgets\"");
        food.ShouldNotContain("href=\"settings?service=store\"");
        Text(food).ShouldContain("Dine-in");

        var saved = await SetAsync(b.Client, $"/settings?service=fastfood&edit={b.Device}", ("late", "20"), ("print", "true"));
        saved.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        saved.Headers.Location!.ToString().ShouldContain("settings?service=fastfood&saved=");
        (await StoredAsync(b.Device)).ShouldBe(Sent with { FastFood = new CounterFastFood(20, true) });
        (await SetAsync(b.Client, $"/settings?service=gadgets&edit={b.Device}", ("quote", "15"), ("deposit", "Half first.\r\nNo refund."))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await StoredAsync(b.Device)).Gadgets.ShouldBe(new CounterGadgets(15, 7, "Half first.\nNo refund.", true));

        // An old page is refused, and another business can't open the counter.
        var url = $"/settings?service=food&edit={b.Device}";
        var old = await b.Client.GetStringAsync(url);
        (await SetAsync(b.Client, url, ("tips", "true"))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        Text(await (await PostAsync(b.Client, url, old, Fields(old, "counter-settings"))).Content.ReadAsStringAsync()).ShouldContain("while you were editing");
        var other = await SignedInAsync();
        Text(await other.Client.GetStringAsync($"/settings/{b.Device}")).ShouldContain("Counter not found");
        (await b.Client.GetStringAsync($"/devices/{b.Device}")).ShouldContain($"href=\"settings/{b.Device}\"");
    }
}
