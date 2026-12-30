using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace UniversalPOS.Portal.Tests;

/// <summary>Sprint 31: the owner sets wallets, billers and fees for all counters.</summary>
public sealed partial class PortalManagementPagesTests
{
    [GeneratedRegex("<input[^>]*>")]
    private static partial Regex InputTag();

    [GeneratedRegex("<select name=\"([^\"]+)\".*?</select>", RegexOptions.Singleline)]
    private static partial Regex SelectTag();

    /// <summary>What a browser sends when the pop-up is saved as it is.</summary>
    private static Dictionary<string, string> Fields(string page, string handler = "setup")
    {
        static string? Attribute(string tag, string name) => Regex.Match(tag, $" {name}=\"([^\"]*)\"") is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
        var form = page[page.IndexOf("name=\"version\"", StringComparison.Ordinal)..page.IndexOf("popup-foot", StringComparison.Ordinal)];
        var fields = new Dictionary<string, string> { ["_handler"] = handler, ["version"] = Regex.Match(page, "name=\"version\" value=\"(\\d+)\"").Groups[1].Value };
        foreach (var tag in InputTag().Matches(form).Select(m => m.Value))
        {
            if (Attribute(tag, "name") is { } name && (Attribute(tag, "type") is not ("checkbox" or "radio") || Regex.IsMatch(tag, " checked[ />]")))
            {
                fields[name] = Attribute(tag, "value") ?? string.Empty;
            }
        }

        foreach (Match select in SelectTag().Matches(form))
        {
            fields[select.Groups[1].Value] = Regex.Match(select.Value, "<option value=\"([^\"]*)\" selected") is { Success: true } on ? on.Groups[1].Value
                : Regex.Match(select.Value, "<option value=\"([^\"]*)\"").Groups[1].Value;
        }

        return fields;
    }

    /// <summary>Opens the pop-up of one item, changes some boxes (null = switched off) and saves.</summary>
    private static async Task<HttpResponseMessage> EditAsync(HttpClient client, string item, params (string Name, string? Value)[] changes)
    {
        var url = $"/ewallet?edit={item}";
        var page = await client.GetStringAsync(url);
        var fields = Fields(page);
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

    private static async Task<string> SavedAsync(HttpClient client, string item, params (string Name, string? Value)[] changes)
    {
        var answer = await EditAsync(client, item, changes);
        answer.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        answer.Headers.Location!.ToString().ShouldEndWith($"ewallet?saved={item}");
        return Text(await client.GetStringAsync($"/ewallet?saved={item}"));
    }

    private static async Task<string> RefusedAsync(HttpClient client, string item, params (string Name, string? Value)[] changes)
    {
        var answer = await EditAsync(client, item, changes);
        answer.StatusCode.ShouldBe(HttpStatusCode.OK);
        return Text(await answer.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Owner_sets_wallets_billers_and_fees_for_all_counters()
    {
        var b = await SignedInAsync();
        var page = await b.Client.GetStringAsync("/ewallet");
        var text = Text(page);
        text.ShouldContain("Nothing changes on your counters until you save here.");
        text.ShouldContain("Counter 1 needs app version 0.38.0"); // it has 0.34.0
        text.ShouldContain("₱10 up to ₱500, then ₱10 per ₱500");
        text.ShouldNotContain("<dialog class=\"popup\"");
        page.ShouldMatch("<details class=\"nav-service\"[^>]* open[^>]*>\\s*<summary[^>]*>.*?E-wallet &amp; bills");
        Text(await b.Client.GetStringAsync("/ewallet?edit=wallet.NOTHING")).ShouldNotContain("<dialog class=\"popup\"");

        // A mistake keeps the pop-up open with what was typed.
        (await RefusedAsync(b.Client, "fee.CashIn", ("how", "percent"))).ShouldContain("Type the percent of the fee, or choose No fee.");
        var refused = await RefusedAsync(b.Client, "service", ("name", "BATELEC II"), ("wallet", ""));
        refused.ShouldContain("BATELEC II: choose one of the wallets.");
        refused.ShouldContain("value=\"BATELEC II\"");

        var saved = await SavedAsync(b.Client, "fee.CashIn", ("how", "percent"), ("percent", "1.5"), ("min", "10"));
        saved.ShouldContain("Online counters have it within moments.");
        saved.ShouldNotContain("Nothing changes on your counters until");
        saved.ShouldContain("1.5%, at least ₱10");
        saved.ShouldContain(">₱15<"); // on ₱1,000
        saved.ShouldContain("₱10 up to ₱500, then ₱10 per ₱500"); // cash-out as it was

        // Two windows: the one opened before somebody else's change is refused.
        var old = await b.Client.GetStringAsync("/ewallet?edit=name");
        (await SavedAsync(b.Client, "wallet", ("name", "Store GoTyme"), ("low", "1,500"))).ShouldContain("Store GoTyme");
        Text(await (await PostAsync(b.Client, "/ewallet?edit=name", old, Fields(old))).Content.ReadAsStringAsync()).ShouldContain("was changed on a counter while you were editing");

        (await SavedAsync(b.Client, "service", ("name", "BATELEC II"), ("kind", "Bills"), ("wallet", "STOREGOTYME"))).ShouldContain("BATELEC II");
        (await SavedAsync(b.Client, "wallet.GCASH", ("low", "3,000"))).ShouldContain("₱3,000");
        (await SavedAsync(b.Client, "service.GLOBE", ("rate", "4"))).ShouldContain(">4%<");
        (await SavedAsync(b.Client, "cashout", ("cashout", "ontop"))).ShouldContain("Paid apart by the customer");
        (await SavedAsync(b.Client, "name", ("namefrom", "5000"))).ShouldContain("Asked from ₱5,000");
        (await RefusedAsync(b.Client, "wallet.MAYA", ("on", null))).ShouldContain("Cash-in, Maya uses Store Maya, which is switched off.");
        await SavedAsync(b.Client, "service.MAYA-IN", ("on", null));
        await SavedAsync(b.Client, "service.MAYA-OUT", ("on", null));
        (await SavedAsync(b.Client, "wallet.MAYA", ("on", null))).ShouldContain("<tr data-row=\"wallet.MAYA\" class=\"fresh is-off\">");

        // Saved as it is: nothing happens.
        await SavedAsync(b.Client, "wallet.GCASH");
        await using var db = factory.OpenAll();
        var record = await db.MasterRecords.AsNoTracking().SingleAsync(m => m.TenantId == b.Tenant && m.Kind == "service_settings");
        record.Id.ShouldBe(b.Tenant);
        record.RowVersion.ShouldBe(10);
    }

    [Fact]
    public async Task The_setup_can_be_shared_as_it_is_and_each_business_has_its_own()
    {
        var b = await SignedInAsync();
        var other = await SignedInAsync();
        (await SavedAsync(b.Client, "all")).ShouldNotContain("Nothing changes on your counters until");
        Text(await b.Client.GetStringAsync("/ewallet?edit=all")).ShouldNotContain("<dialog class=\"popup\""); // only once
        await SavedAsync(b.Client, "wallet.GCASH", ("name", "Only mine"));

        var theirs = Text(await other.Client.GetStringAsync("/ewallet"));
        theirs.ShouldNotContain("Only mine");
        theirs.ShouldContain("Nothing changes on your counters until you save here.");
    }
}
