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

    /// <summary>What a browser sends when the page is saved as it is.</summary>
    private static Dictionary<string, string> Fields(string page)
    {
        static string? Attribute(string tag, string name) => Regex.Match(tag, $" {name}=\"([^\"]*)\"") is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
        var form = page[page.IndexOf("name=\"version\"", StringComparison.Ordinal)..page.IndexOf("savebar", StringComparison.Ordinal)];
        var fields = new Dictionary<string, string> { ["_handler"] = "setup", ["version"] = Regex.Match(page, "name=\"version\" value=\"(\\d+)\"").Groups[1].Value };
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

    [Fact]
    public async Task Owner_sets_wallets_billers_and_fees_for_all_counters()
    {
        var b = await SignedInAsync();
        var page = await b.Client.GetStringAsync("/ewallet");
        var text = Text(page);
        text.ShouldContain("Nothing changes on your counters until you save here.");
        text.ShouldContain("Counter 1 needs app version 0.38.0"); // it has 0.34.0
        text.ShouldContain("₱1,000 pays ₱20");
        page.ShouldMatch("<details class=\"nav-service\"[^>]* open[^>]*>\\s*<summary[^>]*>.*?E-wallet &amp; bills");

        // A mistake keeps what was typed.
        var fields = Fields(page);
        fields["fee.how.CashIn"] = "percent";
        fields["newwallet.name.0"] = "Store GoTyme";
        fields["newservice.name.0"] = "BATELEC II";
        fields["newservice.wallet.0"] = "BILLS";
        var refused = Text(await (await PostAsync(b.Client, "/ewallet", page, new(fields))).Content.ReadAsStringAsync());
        refused.ShouldContain("Cash-in: type the percent of the fee, or choose No fee.");
        refused.ShouldContain("value=\"BATELEC II\"");
        refused.ShouldContain("name=\"newwallet.name.1\"");

        fields["fee.percent.CashIn"] = "1.5";
        fields["fee.min.CashIn"] = "10";
        fields["wallet.low.GCASH"] = "3,000";
        fields["service.rate.GLOBE"] = "4";
        fields["cashout"] = "ontop";
        fields.Remove("service.on.GOVT");
        fields.Remove("wallet.on.MAYA");
        Text(await (await PostAsync(b.Client, "/ewallet", page, new(fields))).Content.ReadAsStringAsync())
            .ShouldContain("Cash-in, Maya uses Store Maya, which is switched off.");
        fields.Remove("service.on.MAYA-IN");
        fields.Remove("service.on.MAYA-OUT");
        var saved = await PostAsync(b.Client, "/ewallet", page, new(fields));
        saved.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        page = await b.Client.GetStringAsync("/ewallet?saved=1");
        text = Text(page);
        text.ShouldContain("Online counters have it within moments.");
        text.ShouldNotContain("Nothing changes on your counters until");
        text.ShouldContain("₱1,000 pays ₱15");
        var now = Fields(page);
        now["version"].ShouldBe("1");
        now["wallet.name.STOREGOTYME"].ShouldBe("Store GoTyme");
        now["service.name.BATELECII"].ShouldBe("BATELEC II");
        now["wallet.low.GCASH"].ShouldBe("3,000");
        now["service.rate.GLOBE"].ShouldBe("4");
        now["cashout"].ShouldBe("ontop");
        now.ContainsKey("wallet.on.MAYA").ShouldBeFalse();
        now.ContainsKey("service.on.GOVT").ShouldBeFalse();
        now.ContainsKey("service.on.MERALCO").ShouldBeTrue();

        // The old page again: refused, because it no longer shows what is saved. The new one unchanged: nothing happens.
        Text(await (await PostAsync(b.Client, "/ewallet", page, new(fields))).Content.ReadAsStringAsync()).ShouldContain("was changed on a counter while you were editing");
        (await PostAsync(b.Client, "/ewallet", page, now)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await using var db = factory.OpenAll();
        var record = await db.MasterRecords.AsNoTracking().SingleAsync(m => m.TenantId == b.Tenant && m.Kind == "service_settings");
        record.Id.ShouldBe(b.Tenant);
        record.RowVersion.ShouldBe(1);
    }

    [Fact]
    public async Task Each_business_has_its_own_setup()
    {
        var b = await SignedInAsync();
        var other = await SignedInAsync();
        var page = await b.Client.GetStringAsync("/ewallet");
        var fields = Fields(page);
        fields["wallet.name.GCASH"] = "Only mine";
        (await PostAsync(b.Client, "/ewallet", page, fields)).StatusCode.ShouldBe(HttpStatusCode.Redirect);

        var theirs = await other.Client.GetStringAsync("/ewallet");
        theirs.ShouldNotContain("Only mine");
        Text(theirs).ShouldContain("Nothing changes on your counters until you save here.");
    }
}
