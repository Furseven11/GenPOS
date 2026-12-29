using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Admin.Portal;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>What stands around every page: the names in the menu, and how a counter is doing in one word (docs/SPRINT-27.md).</summary>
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

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await PortalSetupTests.PostAsync(client, "/login", await client.GetStringAsync("/login"), new() { ["Input.Email"] = email, ["Input.Password"] = "temporary password 1" });
        await PortalSetupTests.PostAsync(client, "/login/code", await client.GetStringAsync("/login/code"), new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(factory, email) });
        var page = WebUtility.HtmlDecode(await client.GetStringAsync("/"));

        var names = Names().Match(page).Groups[1].Value;
        names.ShouldContain(business);
        names.Contains("<span>", StringComparison.Ordinal).ShouldBe(!same);
        page.ShouldContain("<h1 class=\"page-title\">Home</h1>");
        page.ShouldNotContain("crumb");
    }

    [Theory]
    [InlineData(1, "Online", "success")]
    [InlineData(6, "Offline", "neutral")]
    [InlineData(20 * 60, "Offline", "neutral")] // Dec 29: this one read "Uploading, 20 hours ago"
    [InlineData(25 * 60, "Not syncing", "warning")]
    public void A_counter_is_online_only_while_it_is_heard_from(int minutesAgo, string text, string kind)
    {
        var now = DateTimeOffset.UtcNow;
        var d = new PortalDevice(Guid.NewGuid(), "Till", Guid.NewGuid(), "Main", "Windows", "0.36.1", now.AddMinutes(-minutesAgo), now.AddDays(-9), 0, 5, 0, false, null);
        (DeviceState.Text(d, now), DeviceState.Kind(d, now)).ShouldBe((text, kind));
    }

    [GeneratedRegex("account-names nav-text\">(.*?)expand_less", RegexOptions.Singleline)]
    private static partial Regex Names();
}
