using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Admin.Portal;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>What stands around every page: the top bar, the owner's own page, and how a counter is doing in one word (docs/SPRINT-27.md).</summary>
[Collection(PortalCollection.Name)]
public sealed partial class PortalFrameTests(PortalFactory factory)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_owners_name_is_shown_beside_the_business_only_when_it_differs(bool same)
    {
        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        string business;
        await using (var db = factory.OpenAll())
        await using (var scope = factory.Scope())
        {
            var users = scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>().Users.Where(u => u.Email == email);
            var tenant = await users.Select(u => u.TenantId!.Value).SingleAsync();
            business = await db.Tenants.Where(t => t.Id == tenant).Select(t => t.Name).SingleAsync();
            var name = same ? business.ToUpperInvariant() + " " : "Maria Santos";
            await users.ExecuteUpdateAsync(u => u.SetProperty(x => x.DisplayName, name));
        }

        var client = await SignInAsync(email);
        var page = WebUtility.HtmlDecode(await client.GetStringAsync("/"));

        var names = Names().Match(page).Groups[1].Value;
        names.ShouldContain(business);
        names.Contains("<span>", StringComparison.Ordinal).ShouldBe(!same);
        page.ShouldContain("<h1 class=\"page-title\">Home</h1>");
        page.ShouldNotContain("crumb");
        page.ShouldContain("data-zone=\"Asia/Manila\"");
        Regex.Match(page, "data-clock-date>(.*?)<").Groups[1].Value.ShouldBe(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila")).ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture));
        foreach (var place in new[] { "profile", "devices", "remembered-devices" })
        {
            page.ShouldContain($"<a class=\"menu-item\" href=\"{place}\">");
        }
    }

    [Fact]
    public async Task Owner_changes_the_name_and_stays_signed_in()
    {
        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        var client = await SignInAsync(email);
        (await PostProfileAsync(client, "name", new() { ["Name.Value"] = "  " })).StatusCode.ShouldBe(HttpStatusCode.OK); // refused
        (await PostProfileAsync(client, "name", new() { ["Name.Value"] = " Maria Santos " })).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        Names().Match(await client.GetStringAsync("/profile?saved=name")).Groups[1].Value.ShouldContain("<strong>Maria Santos</strong>");
    }

    [Fact]
    public async Task New_password_needs_the_present_one_and_keeps_this_session()
    {
        const string present = "temporary password 1", next = "a new long password";
        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        var client = await SignInAsync(email);

        static Dictionary<string, string> Fields(string current) => new() { ["Password.Current"] = current, ["Password.New"] = next, ["Password.Confirm"] = next };
        (await (await PostProfileAsync(client, "password", Fields("wrong wrong wrong"))).Content.ReadAsStringAsync()).ShouldContain("The present password is not right.");
        (await UserAsync(email)).AccessFailedCount.ShouldBe(1);
        (await SignsInAsync(email, present)).ShouldBeTrue();

        (await PostProfileAsync(client, "password", Fields(present))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await client.GetAsync("/profile")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SignsInAsync(email, present)).ShouldBeFalse();
        (await SignsInAsync(email, next)).ShouldBeTrue();
    }

    [Fact]
    public async Task Guessing_the_present_password_on_an_open_page_locks_the_account()
    {
        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        var client = await SignInAsync(email);
        Dictionary<string, string> Fields(string current) => new() { ["Password.Current"] = current, ["Password.New"] = "a new long password", ["Password.Confirm"] = "a new long password" };
        for (var i = 0; i < 10 && (await UserAsync(email)).LockoutEnd is null; i++)
        {
            await PostProfileAsync(client, "password", Fields("wrong wrong wrong"));
        }

        (await (await PostProfileAsync(client, "password", Fields("temporary password 1"))).Content.ReadAsStringAsync()).ShouldContain("Too many wrong passwords.");
        (await SignsInAsync(email, "a new long password")).ShouldBeFalse();
    }

    [Theory]
    [InlineData(1, "Online", "success")]
    [InlineData(6, "Offline", "neutral")]
    [InlineData(20 * 60, "Offline", "neutral")] // Dec 29: this one read "Uploading, 20 hours ago"
    [InlineData(25 * 60, "Offline", "neutral")]
    public void A_counter_is_online_only_while_it_is_heard_from(int minutesAgo, string text, string kind)
    {
        var now = DateTimeOffset.UtcNow;
        var d = new PortalDevice(Guid.NewGuid(), "Till", Guid.NewGuid(), "Main", "Windows", "0.36.1", now.AddMinutes(-minutesAgo), now.AddDays(-9), 0, 5, 0, false, null);
        (DeviceState.Text(d, now), DeviceState.Kind(d, now)).ShouldBe((text, kind));
    }

    [Fact]
    public void Blocked_and_never_synced_counters_are_not_online()
    {
        var now = DateTimeOffset.UtcNow;
        PortalDevice Till(DateTimeOffset? last, bool blocked) => new(Guid.NewGuid(), "Till", Guid.NewGuid(), "Main", "Windows", "0.36.1", last, last?.AddDays(-9), 0, 5, 0, blocked, null);
        PortalDevice on = Till(now, false), blocked = Till(now, true), never = Till(null, false);
        DeviceState.Text(blocked, now).ShouldBe("Blocked");
        DeviceState.Text(never, now).ShouldBe("Never synced");
        DeviceState.Text(blocked with { BlockedReason = "moved to Town branch" }, now).ShouldBe("Moved");
        DeviceState.Count([on, blocked, never], now).ShouldBe("1 of 2 online");
    }

    private async Task<HttpClient> SignInAsync(string email)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await PortalSetupTests.PostAsync(client, "/login", await client.GetStringAsync("/login"), new() { ["Input.Email"] = email, ["Input.Password"] = "temporary password 1" });
        await PortalSetupTests.PostAsync(client, "/login/code", await client.GetStringAsync("/login/code"), new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(factory, email) });
        return client;
    }

    private async Task<bool> SignsInAsync(string email, string password)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await PortalSetupTests.PostAsync(client, "/login", await client.GetStringAsync("/login"), new() { ["Input.Email"] = email, ["Input.Password"] = password });
        return response.StatusCode == HttpStatusCode.Redirect;
    }

    /// <summary>Sends one of the two forms of the Profile page, with only its own hidden boxes.</summary>
    private static async Task<HttpResponseMessage> PostProfileAsync(HttpClient client, string form, Dictionary<string, string> fields)
    {
        var page = await client.GetStringAsync("/profile");
        var own = page.Split("<form").Single(f => f.Contains($"name=\"_handler\" value=\"{form}\"", StringComparison.Ordinal));
        return await PortalSetupTests.PostAsync(client, "/profile", own, fields);
    }

    private async Task<PortalUser> UserAsync(string email)
    {
        await using var scope = factory.Scope();
        return await scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>().Users.AsNoTracking().SingleAsync(u => u.Email == email);
    }

    [GeneratedRegex("account-names\">(.*?)expand_more", RegexOptions.Singleline)]
    private static partial Regex Names();
}
