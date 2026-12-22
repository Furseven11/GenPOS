using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>First setup works once, and a finished account can't be taken over through /setup.</summary>
[Collection(PortalCollection.Name)]
public sealed partial class PortalSetupTests(PortalFactory factory)
{
    private const string TemporaryPassword = "temporary password 1";
    private const string OwnPassword = "my own long password";

    [Fact]
    public async Task Setup_works_once_and_the_code_sign_in_survives_the_session_recheck()
    {
        await using var portal = RecheckingPortal();
        var email = await CreateUserAsync(portal);
        var client = Client(portal);

        (await SignInAsync(client, email, TemporaryPassword)).ShouldEndWith("/setup");
        var page = await client.GetAsync("/setup");
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        var done = await PostAsync(client, "/setup", await page.Content.ReadAsStringAsync(), await SetupFieldsAsync(portal, email, OwnPassword));
        done.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        // The session is rechecked on every request here (30 minutes apart in production).
        for (var i = 0; i < 3; i++)
        {
            (await client.GetAsync("/")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var again = await client.GetAsync("/setup");
        again.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        PathOf(again).ShouldBe("/");
    }

    [Fact]
    public async Task Code_sign_in_survives_the_session_recheck_until_the_account_is_reset()
    {
        await using var portal = RecheckingPortal();
        var email = await CreateUserAsync(portal);
        await FinishSetupAsync(portal, email);
        var client = Client(portal);

        (await SignInAsync(client, email, TemporaryPassword)).ShouldStartWith("/login/code");
        var page = await client.GetStringAsync("/login/code");
        var signedIn = await PostAsync(client, "/login/code", page, new() { ["Input.Code"] = await CodeAsync(portal, email) });
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await client.GetAsync("/")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await using (var scope = portal.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByEmailAsync(email))!);
        }

        var afterReset = await client.GetAsync("/");
        afterReset.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        PathOf(afterReset).ShouldBe("/login");
    }

    [Fact]
    public async Task Finished_account_refuses_the_setup_page_and_a_new_password()
    {
        var email = await CreateUserAsync(factory);
        var client = Client(factory);
        (await SignInAsync(client, email, TemporaryPassword)).ShouldEndWith("/setup");
        var form = await client.GetStringAsync("/setup"); // a form opened before setup was finished elsewhere
        await FinishSetupAsync(factory, email);

        var get = await client.GetAsync("/setup");
        get.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        PathOf(get).ShouldBe("/login");
        (await get.Content.ReadAsStringAsync()).ShouldNotContain("class=\"key\"");

        var post = await PostAsync(client, "/setup", form, await SetupFieldsAsync(factory, email, "an attackers password"));
        post.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        PathOf(post).ShouldBe("/login");

        await using var scope = factory.Scope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
        var user = (await users.FindByEmailAsync(email))!;
        (await users.CheckPasswordAsync(user, TemporaryPassword)).ShouldBeTrue();
        (await users.CheckPasswordAsync(user, "an attackers password")).ShouldBeFalse();
    }

    /// <summary>The same portal, but every request rechecks the session instead of one request each 30 minutes.</summary>
    private WebApplicationFactory<Program> RecheckingPortal() => factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        s.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero)));

    private static HttpClient Client(WebApplicationFactory<Program> portal) =>
        portal.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    internal static async Task<string> CreateUserAsync(WebApplicationFactory<Program> portal)
    {
        await using var scope = portal.Services.CreateAsyncScope();
        var code = "S" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var tenant = new Tenant(Guid.CreateVersion7(), code, "Store " + code, DateTimeOffset.UtcNow);
        var db = scope.ServiceProvider.GetRequiredService<CloudDbContext>();
        db.Add(tenant);
        await db.SaveChangesAsync();

        var email = $"{code.ToLowerInvariant()}@example.com";
        var users = scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
        var user = new PortalUser
        {
            Id = Guid.CreateVersion7(), UserName = email, Email = email, EmailConfirmed = true, TenantId = tenant.Id,
            MustFinishSetup = true, CreatedAt = DateTimeOffset.UtcNow, LockoutEnabled = true,
        };
        (await users.CreateAsync(user, TemporaryPassword)).Succeeded.ShouldBeTrue();
        await users.ResetAuthenticatorKeyAsync(user);
        return email;
    }

    /// <summary>Marks setup as finished in the database only, so sessions that are already open stay valid.</summary>
    internal static async Task FinishSetupAsync(WebApplicationFactory<Program> portal, string email)
    {
        await using var scope = portal.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>();
        (await db.Users.Where(u => u.Email == email).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.MustFinishSetup, false)
            .SetProperty(x => x.TwoFactorEnabled, true))).ShouldBe(1);
    }

    private static async Task<string> SignInAsync(HttpClient client, string email, string password)
    {
        var page = await client.GetStringAsync("/login");
        var response = await PostAsync(client, "/login", page, new() { ["Input.Email"] = email, ["Input.Password"] = password });
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return PathOf(response);
    }

    private static async Task<Dictionary<string, string>> SetupFieldsAsync(WebApplicationFactory<Program> portal, string email, string password) => new()
    {
        ["Input.Password"] = password, ["Input.Confirm"] = password, ["Input.Code"] = await CodeAsync(portal, email),
    };

    internal static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string page, Dictionary<string, string> fields)
    {
        foreach (Match input in HiddenInput().Matches(page))
        {
            fields[input.Groups["name"].Value] = WebUtility.HtmlDecode(input.Groups["value"].Value);
        }

        using var content = new FormUrlEncodedContent(fields);
        return await client.PostAsync(path, content);
    }

    private static string PathOf(HttpResponseMessage response) =>
        new Uri(new Uri("http://localhost"), response.Headers.Location!).AbsolutePath;

    /// <summary>The code the owner's authenticator app would show now (RFC 6238, SHA-1, 30 s, 6 digits).</summary>
    internal static async Task<string> CodeAsync(WebApplicationFactory<Program> portal, string email)
    {
        await using var scope = portal.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
        var secret = (await users.GetAuthenticatorKeyAsync((await users.FindByEmailAsync(email))!))!;
        var bits = string.Concat(secret.Select(c => Convert.ToString("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c, StringComparison.Ordinal), 2).PadLeft(5, '0')));
        var key = bits.Chunk(8).Where(b => b.Length == 8).Select(b => Convert.ToByte(new string(b), 2)).ToArray();
        var counter = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
#pragma warning disable CA5350 // the authenticator standard uses SHA-1
        var hash = HMACSHA1.HashData(key, counter);
#pragma warning restore CA5350
        var number = BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(hash[^1] & 0xf)) & 0x7fffffff;
        return (number % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    [GeneratedRegex("<input type=\"hidden\" name=\"(?<name>[^\"]+)\" value=\"(?<value>[^\"]*)\"")]
    private static partial Regex HiddenInput();
}
