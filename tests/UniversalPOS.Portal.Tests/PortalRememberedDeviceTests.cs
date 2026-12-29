using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Admin.Portal;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>"Remember this device" at the authenticator code (docs/SPRINT-26.md).</summary>
[Collection(PortalCollection.Name)]
public sealed partial class PortalRememberedDeviceTests(PortalFactory factory)
{
    private const string Password = "temporary password 1"; // from PortalSetupTests.CreateUserAsync

    [Fact]
    public async Task Code_is_asked_every_time_unless_the_box_is_ticked()
    {
        await using var portal = OpenPortal();
        var email = await OwnerAsync(portal);
        var client = Client(portal);
        await SignInAsync(portal, client, email, remember: false);
        await SignOutAsync(client);

        (await PasswordAsync(client, email)).ShouldBe("/login/code");
        (await client.GetStringAsync("/login/code")).ShouldContain("Remember this device for 15 days");
        PathOf(await client.GetAsync("/")).ShouldBe("/login");
    }

    [Fact]
    public async Task Box_on_the_sign_in_page_only_ticks_the_one_at_the_code()
    {
        await using var portal = OpenPortal();
        var email = await OwnerAsync(portal);
        var client = Client(portal);
        var response = await PostAsync(client, "/login", new() { ["Input.Email"] = email, ["Input.Password"] = Password, ["Input.Remember"] = "true" });
        var next = new Uri(new Uri("http://localhost"), response.Headers.Location!).PathAndQuery;
        Regex.Match(await client.GetStringAsync(next), "<input[^>]*Input.Remember[^>]*>").Value.ShouldContain("checked");
        Regex.Match(await client.GetStringAsync("/login/code"), "<input[^>]*Input.Remember[^>]*>").Value.ShouldNotContain("checked");
        (await RowsAsync(portal, email)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Remembered_device_needs_the_password_only_and_other_devices_still_need_the_code()
    {
        await using var portal = OpenPortal();
        var email = await OwnerAsync(portal);
        var client = Client(portal);
        var cookie = await SignInAsync(portal, client, email, remember: true);
        cookie.ShouldNotBeNull();
        cookie.ShouldContain("httponly", Case.Insensitive);
        cookie.ShouldContain("samesite=strict", Case.Insensitive);
        await SignOutAsync(client);

        // The cookie alone opens nothing, and neither does a wrong password.
        PathOf(await client.GetAsync("/")).ShouldBe("/login");
        PathOf(await client.GetAsync("/login/code")).ShouldBe("/login");
        (await PostAsync(client, "/login", new() { ["Input.Email"] = email, ["Input.Password"] = "wrong wrong wrong" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        PathOf(await client.GetAsync("/login/code")).ShouldBe("/login");

        (await PasswordAsync(client, email)).ShouldBe("/login/code");
        var through = await client.GetAsync("/login/code?returnUrl=%2Fdevices");
        PathOf(through).ShouldBe("/devices");
        for (var i = 0; i < 3; i++)
        {
            (await client.GetAsync("/devices")).StatusCode.ShouldBe(HttpStatusCode.OK); // the session is rechecked each time here
        }

        var other = Client(portal);
        await PasswordAsync(other, email);
        (await other.GetAsync("/login/code")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Only a hash is stored.
        var secret = Cookie().Match(cookie).Groups["secret"].Value;
        (await RowsAsync(portal, email)).ShouldHaveSingleItem().Value!.ShouldNotContain(secret);
    }

    [Fact]
    public async Task Cookie_of_one_owner_or_a_changed_cookie_does_not_help()
    {
        await using var portal = OpenPortal();
        var (email, other) = (await OwnerAsync(portal), await OwnerAsync(portal));
        var match = Cookie().Match((await SignInAsync(portal, Client(portal), email, remember: true))!);
        var value = match.Groups["id"].Value + "." + match.Groups["secret"].Value;
        (await CodeSkippedAsync(portal, email, value)).ShouldBeTrue();
        (await CodeSkippedAsync(portal, other, value)).ShouldBeFalse();
        foreach (var bad in new[] { match.Groups["id"].Value, match.Groups["id"].Value + ".", value + "x", "." + match.Groups["secret"].Value, value + ".x", "AuthenticatorKey.x" })
        {
            (await CodeSkippedAsync(portal, email, bad)).ShouldBeFalse(bad);
        }
    }

    [Fact]
    public async Task It_ends_after_15_days_however_often_it_is_used()
    {
        var clock = new MovingClock();
        await using var portal = OpenPortal(s => s.AddSingleton<IClock>(clock));
        var email = await OwnerAsync(portal);
        var match = Cookie().Match((await SignInAsync(portal, Client(portal), email, remember: true))!);
        var value = match.Groups["id"].Value + "." + match.Groups["secret"].Value;
        clock.Ahead = TimeSpan.FromDays(14);
        (await CodeSkippedAsync(portal, email, value)).ShouldBeTrue();
        clock.Ahead = TimeSpan.FromDays(15) + TimeSpan.FromMinutes(1);
        (await CodeSkippedAsync(portal, email, value)).ShouldBeFalse();
    }

    [Fact]
    public async Task New_password_or_reset_ends_it_at_once()
    {
        await using var portal = OpenPortal();
        var email = await OwnerAsync(portal);
        var match = Cookie().Match((await SignInAsync(portal, Client(portal), email, remember: true))!);
        var value = match.Groups["id"].Value + "." + match.Groups["secret"].Value;
        await using (var scope = portal.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
            var user = (await users.FindByEmailAsync(email))!;
            (await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), Password)).Succeeded.ShouldBeTrue();
        }

        (await CodeSkippedAsync(portal, email, value)).ShouldBeFalse();
    }

    [Fact]
    public async Task Owner_sees_and_forgets_devices()
    {
        await using var portal = OpenPortal();
        var email = await OwnerAsync(portal);
        var (pc, phone) = (Client(portal), Client(portal));
        pc.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36");
        phone.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1");
        await SignInAsync(portal, pc, email, remember: true);
        var phoneId = Cookie().Match((await SignInAsync(portal, phone, email, remember: true))!).Groups["id"].Value;

        var page = await pc.GetStringAsync("/remembered-devices");
        page.ShouldContain("Chrome on Windows (this device)");
        page.ShouldContain("Safari on iPhone");

        // Another owner can't remove it.
        var stranger = Client(portal);
        await SignInAsync(portal, stranger, await OwnerAsync(portal), remember: false);
        (await FormAsync(stranger, "forget", new() { ["device"] = phoneId })).ShouldContain("already forgotten");

        var after = await FormAsync(pc, "forget", new() { ["device"] = phoneId });
        after.ShouldContain("Chrome on Windows (this device)");
        after.ShouldNotContain("Safari on iPhone");
        await SignOutAsync(phone);
        await PasswordAsync(phone, email);
        (await phone.GetAsync("/login/code")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await SignOutAsync(pc);
        await PasswordAsync(pc, email);
        PathOf(await pc.GetAsync("/login/code")).ShouldBe("/");
    }

    [Fact]
    public async Task Sign_out_everywhere_else_keeps_only_this_session()
    {
        await using var portal = OpenPortal();
        var email = await OwnerAsync(portal);
        var (pc, phone) = (Client(portal), Client(portal));
        await SignInAsync(portal, phone, email, remember: true);
        await SignInAsync(portal, pc, email, remember: true);

        (await FormAsync(pc, "others", [])).ShouldContain("Every other device needs your password and a code");
        (await RowsAsync(portal, email)).ShouldBeEmpty();
        (await pc.GetAsync("/devices")).StatusCode.ShouldBe(HttpStatusCode.OK);
        PathOf(await phone.GetAsync("/devices")).ShouldBe("/login");
        await PasswordAsync(phone, email);
        (await phone.GetAsync("/login/code")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Switched_off_it_also_stops_devices_remembered_before()
    {
        await using var portal = OpenPortal();
        var email = await OwnerAsync(portal);
        var match = Cookie().Match((await SignInAsync(portal, Client(portal), email, remember: true))!);
        await using var off = portal.WithWebHostBuilder(b => b.UseSetting("Portal:RememberDays", "0"));
        (await CodeSkippedAsync(off, email, match.Groups["id"].Value + "." + match.Groups["secret"].Value)).ShouldBeFalse();
        var client = Client(off);
        await PasswordAsync(client, email);
        (await client.GetStringAsync("/login/code")).ShouldNotContain("Remember this device");
        (await SignInAsync(off, client, email, remember: true)).ShouldBeNull();
    }

    [Fact]
    public async Task A_shorter_time_also_counts_for_devices_remembered_before()
    {
        var clock = new MovingClock();
        await using var before = OpenPortal(s => s.AddSingleton<IClock>(clock)).WithWebHostBuilder(b => b.UseSetting("Portal:RememberDays", "30"));
        var email = await OwnerAsync(before);
        var match = Cookie().Match((await SignInAsync(before, Client(before), email, remember: true))!);
        var cookie = match.Groups["id"].Value + "." + match.Groups["secret"].Value;
        clock.Ahead = TimeSpan.FromDays(16);
        (await CodeSkippedAsync(before, email, cookie)).ShouldBeTrue();
        await using var now = OpenPortal(s => s.AddSingleton<IClock>(clock));
        (await CodeSkippedAsync(now, email, cookie)).ShouldBeFalse();
    }

    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/140.0.0.0 Safari/537.36 Edg/140.0.0.0", "Edge on Windows")]
    [InlineData("Mozilla/5.0 (Linux; Android 14; Z108) Chrome/140.0.0.0 Mobile Safari/537.36", "Chrome on Android")]
    [InlineData("<script>alert(1)</script>", "A browser on an unknown device")]
    [InlineData(null, "A browser on an unknown device")]
    public void Browser_names_are_fixed_words(string? agent, string name) => BrowserName.From(agent).ShouldBe(name);

    private WebApplicationFactory<Program> OpenPortal(Action<IServiceCollection>? more = null) => factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
    {
        s.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
        more?.Invoke(s);
    }));

    private static HttpClient Client(WebApplicationFactory<Program> portal) => portal.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<string> OwnerAsync(WebApplicationFactory<Program> portal)
    {
        var email = await PortalSetupTests.CreateUserAsync(portal);
        await PortalSetupTests.FinishSetupAsync(portal, email);
        return email;
    }

    /// <summary>Signs in with password and code; returns the remembered-device cookie, if one was set.</summary>
    private static async Task<string?> SignInAsync(WebApplicationFactory<Program> portal, HttpClient client, string email, bool remember)
    {
        (await PasswordAsync(client, email)).ShouldBe("/login/code");
        var fields = new Dictionary<string, string> { ["Input.Code"] = await PortalSetupTests.CodeAsync(portal, email) };
        if (remember)
        {
            fields["Input.Remember"] = "true";
        }

        var response = await PostAsync(client, "/login/code", fields);
        PathOf(response).ShouldBe("/");
        return response.Headers.TryGetValues("Set-Cookie", out var set) ? set.SingleOrDefault(c => Cookie().IsMatch(c)) : null;
    }

    private static async Task<string> PasswordAsync(HttpClient client, string email) =>
        PathOf(await PostAsync(client, "/login", new() { ["Input.Email"] = email, ["Input.Password"] = Password }));

    private static async Task<bool> CodeSkippedAsync(WebApplicationFactory<Program> portal, string email, string cookie)
    {
        var client = Client(portal);
        await PasswordAsync(client, email);
        await using var scope = portal.Services.CreateAsyncScope();
        var id = (await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByEmailAsync(email))!.Id;
        using var request = new HttpRequestMessage(HttpMethod.Get, "/login/code");
        request.Headers.Add("Cookie", $"tm_portal_device_{id:N}={cookie}");
        return (await client.SendAsync(request)).StatusCode == HttpStatusCode.Redirect;
    }

    private static async Task SignOutAsync(HttpClient client)
    {
        var page = await client.GetStringAsync("/remembered-devices");
        PathOf(await PortalSetupTests.PostAsync(client, "/logout", page[..page.IndexOf("<main", StringComparison.Ordinal)], [])).ShouldBe("/login");
    }

    private static async Task<string> FormAsync(HttpClient client, string form, Dictionary<string, string> fields)
    {
        var page = await client.GetStringAsync("/remembered-devices");
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>(fields) { ["_handler"] = form, ["__RequestVerificationToken"] = token });
        var response = await client.PostAsync("/remembered-devices", content);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<List<IdentityUserToken<Guid>>> RowsAsync(WebApplicationFactory<Program> portal, string email)
    {
        await using var scope = portal.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>();
        var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        return await db.UserTokens.AsNoTracking().Where(t => t.UserId == id && t.LoginProvider == RememberedDeviceService.Store).ToListAsync();
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, Dictionary<string, string> fields) =>
        await PortalSetupTests.PostAsync(client, path, await client.GetStringAsync(path), fields);

    private static string PathOf(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return new Uri(new Uri("http://localhost"), response.Headers.Location!).AbsolutePath;
    }

    [GeneratedRegex(@"^tm_portal_device_[0-9a-f]{32}=(?<id>[0-9a-f]{32})\.(?<secret>[\w-]+);")]
    private static partial Regex Cookie();

    private sealed class MovingClock : IClock
    {
        public TimeSpan Ahead { get; set; }

        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow + Ahead;
    }
}
