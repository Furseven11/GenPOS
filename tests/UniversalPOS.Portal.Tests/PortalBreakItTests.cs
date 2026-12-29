using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace UniversalPOS.Portal.Tests;

/// <summary>Sprint 18: somebody who types nonsense on purpose. Nothing may end in a server error.</summary>
[Collection(PortalCollection.Name)]
public sealed class PortalBreakItTests(PortalFactory factory)
{
    private static readonly string[] Nasty =
    [
        "%00", "a%00b", "%27%3B%20DROP%20TABLE%20users%3B--", "%3Cscript%3Ealert(1)%3C%2Fscript%3E", "%25%5F%5C", "-1", "0", "99999999999999999999",
        "2147483647", "NaN", "1e400", "%F0%9F%98%80", "%FF%FE", "%ED%A0%80", new('x', 5000), "", "2026-13", "0001-01", "9999-12", "00000000-0000-0000-0000-000000000000",
    ];

    [Fact]
    public async Task Addresses_changed_by_hand_never_end_in_a_server_error()
    {
        var (client, tenant) = await SignedInAsync();
        var product = await PortalCatalogTests.SeedProductForAsync(factory, tenant);
        var paths = new List<string>
        {
            "/?period=today&period=week", "/products?page=1&page=2", "/products/nope", $"/products/{Guid.NewGuid()}", $"/products/{product}?x=%00", $"/staff/{Guid.NewGuid()}",
            $"/staff/roles/{Guid.NewGuid()}", $"/devices/{Guid.NewGuid()}/block", "/..%2f..%2fetc%2fpasswd", "/updates/..%2fmanifest.json",
        };
        foreach (var n in Nasty)
        {
            paths.AddRange([$"/?store={n}", $"/?period={n}", $"/sales?store={n}&period={n}", $"/products?q={n}", $"/products?page={n}",
                $"/profit?store={n}&period={n}", $"/reports?tab={n}", $"/reports?tab=stock&store={n}", $"/reports?tab=gadgets&serial={n}", $"/reports?period={n}",
                $"/serials?q={n}&show={n}&store={n}", $"/serials?show=all&q={n}", $"/serials/unit?store={n}&item={n}&sn={n}",
                $"/reports/monthly.csv?month={n}", $"/reports/monthly.csv?month=2026-12&store={n}", $"/welcome?code={n}", $"/login?returnUrl={n}&google={n}"]);
        }

        var failed = new List<string>();
        foreach (var path in paths)
        {
            using var answer = await client.GetAsync(new Uri(path, UriKind.Relative));
            if ((int)answer.StatusCode >= 500)
            {
                failed.Add($"{(int)answer.StatusCode} {path[..Math.Min(path.Length, 80)]}");
            }
        }

        failed.ShouldBeEmpty();
    }

    [Fact]
    public async Task Nonsense_typed_into_the_forms_never_ends_in_a_server_error()
    {
        var (client, tenant) = await SignedInAsync();
        var product = await PortalCatalogTests.SeedProductForAsync(factory, tenant);
        string[] typed = ["a\0b", "'; DROP TABLE users;--", "<script>alert(1)</script>", new('x', 5000), "-5", "99999999999999999999999999", "1e9", "\u202Eevil", "\uD800", "   ", "😀😀"];
        var price = System.Text.RegularExpressions.Regex.Match(await client.GetStringAsync($"/products/{product}"), "name=\"(price\\.[^\"]+)\"").Groups[1].Value;
        price.ShouldNotBeEmpty();
        var failed = new List<string>();
        foreach (var t in typed)
        {
            await TryAsync("/staff/new", new() { ["username"] = t, ["name"] = t, ["store"] = t, ["allRole"] = t });
            await TryAsync($"/products/{product}", new() { ["name"] = t, ["receiptName"] = t, ["category"] = t, ["active"] = "true" });
            await TryAsync($"/products/{product}", new() { ["name"] = "Coke 1L", ["receiptName"] = "Coke", ["active"] = "true", [price] = t });
            await TryAsync("/devices", new() { ["Input.StoreId"] = t, ["Input.Hours"] = t, ["Input.Note"] = t });
            await TryAsync("/modules", new() { ["module"] = t });
        }

        var stranger = Client();
        foreach (var t in typed)
        {
            using var answer = await PortalSetupTests.PostAsync(stranger, "/login", await stranger.GetStringAsync("/login"), new() { ["Input.Email"] = t, ["Input.Password"] = t });
            Check(answer, "/login", t);
        }

        failed.ShouldBeEmpty();
        await using var db = factory.OpenAll();
        (await db.Products.SingleAsync(p => p.Id == product)).Name.Length.ShouldBeLessThanOrEqualTo(120);

        async Task TryAsync(string path, Dictionary<string, string> fields)
        {
            using var page = await client.GetAsync(new Uri(path, UriKind.Relative));
            if (page.StatusCode != HttpStatusCode.OK)
            {
                failed.Add($"{(int)page.StatusCode} GET {path}");
                return;
            }

            using var answer = await PortalSetupTests.PostAsync(client, path, await page.Content.ReadAsStringAsync(), fields);
            Check(answer, path, string.Join('|', fields.Values.Distinct().Select(v => v[..Math.Min(v.Length, 20)])));
        }

        void Check(HttpResponseMessage answer, string path, string t)
        {
            if ((int)answer.StatusCode >= 500)
            {
                failed.Add($"{(int)answer.StatusCode} POST {path}: {t[..Math.Min(t.Length, 60)]}");
            }
        }
    }

    private HttpClient Client() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private async Task<(HttpClient Client, Guid Tenant)> SignedInAsync()
    {
        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        var client = Client();
        await PortalSetupTests.PostAsync(client, "/login", await client.GetStringAsync("/login"), new() { ["Input.Email"] = email, ["Input.Password"] = "temporary password 1" });
        (await PortalSetupTests.PostAsync(client, "/login/code", await client.GetStringAsync("/login/code"),
            new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(factory, email) })).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await using var scope = factory.Scope();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<UniversalPOS.Infrastructure.Postgres.Portal.PortalUser>>();
        return (client, (await users.FindByEmailAsync(email))!.TenantId!.Value);
    }
}
