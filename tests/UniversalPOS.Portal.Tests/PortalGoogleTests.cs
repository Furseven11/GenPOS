using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>
/// "Sign in with Google" only finds the owner's existing account and always asks the authenticator code after it.
/// Google itself can't be reached from tests: a test-only endpoint stands in for its answer (the external cookie).
/// </summary>
[Collection(PortalCollection.Name)]
public sealed partial class PortalGoogleTests(PortalFactory factory)
{
    [Fact]
    public async Task Google_button_shows_only_when_the_server_has_a_Google_client()
    {
        var off = await Client(factory).GetStringAsync("/login");
        off.ShouldNotContain("Sign in with Google");

        await using var portal = GooglePortal();
        var client = Client(portal);
        var page = await client.GetStringAsync("/login");
        page.ShouldContain("Sign in with Google");

        // The button posts with the page's antiforgery token and goes to Google with PKCE and only openid + email.
        var go = await PostAsync(client, "/login/google", FormOf(page, "login/google"));
        go.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var to = Uri.UnescapeDataString(go.Headers.Location!.AbsoluteUri);
        to.ShouldStartWith("https://accounts.google.com/o/oauth2/v2/auth");
        to.ShouldContain("client_id=test-client.apps.googleusercontent.com");
        to.ShouldContain("code_challenge=");
        to.ShouldContain("scope=openid email");
        to.ShouldNotContain("test-secret");

        // Without the token it goes nowhere.
        var forged = await client.PostAsync("/login/google", new FormUrlEncodedContent(new Dictionary<string, string>()));
        forged.Headers.Location!.ToString().ShouldBe("/login");
    }

    [Fact]
    public async Task Google_then_the_authenticator_code_signs_the_owner_in_and_links_that_Google_account()
    {
        await using var portal = GooglePortal();
        var email = await PortalSetupTests.CreateUserAsync(portal);
        await PortalSetupTests.FinishSetupAsync(portal, email);
        var client = Client(portal);
        var sub = Guid.NewGuid().ToString("N");

        var page = await GoogleAnswersAsync(client, sub, email, verified: true);
        page.ShouldContain("Google account checked");
        (await client.GetAsync("/")).StatusCode.ShouldBe(HttpStatusCode.Redirect); // not signed in by Google alone

        var codePage = await client.GetStringAsync("/login/code");
        var signedIn = await PortalSetupTests.PostAsync(client, "/login/code", codePage,
            new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(portal, email) });
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await client.GetAsync("/")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await using var scope = portal.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
        (await users.FindByLoginAsync("Google", sub))!.Email.ShouldBe(email);

        // A different Google account with the same email can't take the place of the linked one.
        (await GoogleAnswersAsync(Client(portal), "someone-else", email, verified: true)).ShouldContain("different Google account");
    }

    [Theory]
    [InlineData("unverified", "verified this account")]
    [InlineData("no-account", "no TindahanMate owner account")]
    [InlineData("setup-pending", "Finish the first setup")]
    public async Task Google_never_creates_an_account_or_skips_setup(string kind, string message)
    {
        await using var portal = GooglePortal();
        var email = await PortalSetupTests.CreateUserAsync(portal);
        if (kind != "setup-pending")
        {
            await PortalSetupTests.FinishSetupAsync(portal, email);
        }

        var client = Client(portal);
        var page = await GoogleAnswersAsync(client, Guid.NewGuid().ToString("N"),
            kind == "no-account" ? "stranger@example.com" : email, verified: kind != "unverified");
        page.ShouldContain(message);
        (await client.GetAsync("/login/code")).StatusCode.ShouldBe(HttpStatusCode.Redirect); // no code step either

        await using var scope = portal.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
        (await users.FindByEmailAsync("stranger@example.com")).ShouldBeNull();
        (await users.GetLoginsAsync((await users.FindByEmailAsync(email))!)).ShouldBeEmpty();
    }

    /// <summary>The portal with a (fake) Google client and a test-only stand-in for Google's answer.</summary>
    private WebApplicationFactory<Program> GooglePortal() => factory.WithWebHostBuilder(b =>
    {
        b.UseSetting("Portal:Google:ClientId", "test-client.apps.googleusercontent.com");
        b.UseSetting("Portal:Google:ClientSecret", "test-secret");
        b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, FakeGoogleAnswer>());
    });

    /// <summary>What the Google handler does after a good answer from Google: the external cookie with who signed in.</summary>
    private static async Task<string> GoogleAnswersAsync(HttpClient client, string sub, string email, bool verified)
    {
        var answer = await client.GetAsync($"/test/google?sub={sub}&email={Uri.EscapeDataString(email)}&verified={verified}");
        answer.StatusCode.ShouldBe(HttpStatusCode.OK);
        var done = await client.GetAsync("/login/google/done");
        done.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await done.Content.ReadAsStringAsync();
    }

    internal sealed class FakeGoogleAnswer : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            // Not app.Map: that would put the cookie on the /test/google path only.
            app.Use(async (http, nextStep) =>
            {
                if (http.Request.Path != "/test/google")
                {
                    await nextStep(http);
                    return;
                }

                var q = http.Request.Query;
                var identity = new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, q["sub"].ToString()),
                    new Claim(ClaimTypes.Email, q["email"].ToString()),
                    new Claim("email_verified", q["verified"].ToString()),
                ], "Google");
                var props = new AuthenticationProperties { Items = { ["LoginProvider"] = "Google" } };
                await http.SignInAsync(IdentityConstants.ExternalScheme, new ClaimsPrincipal(identity), props);
            });
            next(app);
        };
    }

    private static HttpClient Client(WebApplicationFactory<Program> portal) =>
        portal.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static Dictionary<string, string> FormOf(string page, string action)
    {
        var form = Regex.Match(page, $"<form[^>]*action=\"{Regex.Escape(action)}\"[^>]*>(?<body>.*?)</form>", RegexOptions.Singleline).Groups["body"].Value;
        return HiddenInput().Matches(form).ToDictionary(m => m.Groups["name"].Value, m => WebUtility.HtmlDecode(m.Groups["value"].Value));
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, Dictionary<string, string> fields) =>
        client.PostAsync(path, new FormUrlEncodedContent(fields));

    [GeneratedRegex("<input type=\"hidden\" name=\"(?<name>[^\"]+)\" value=\"(?<value>[^\"]*)\"")]
    private static partial Regex HiddenInput();
}
