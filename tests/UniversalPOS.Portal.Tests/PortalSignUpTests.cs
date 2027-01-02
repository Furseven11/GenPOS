using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalPOS.Admin.Portal;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>Owners making their own account (docs/SPRINT-11.md §2 and §5).</summary>
[Collection(PortalCollection.Name)]
public sealed partial class PortalSignUpTests(PortalFactory factory)
{
    private const string Password = "my own long password";

    [Fact]
    public async Task Sign_up_is_closed_by_default()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var page = await client.GetStringAsync("/signup");
        page.ShouldContain("not open yet");
        page.ShouldNotContain("<form");
        (await client.GetStringAsync("/login")).ShouldNotContain("href=\"signup\"");
        (await client.GetAsync("/signup/code")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await using var scope = factory.Scope();
        await Should.ThrowAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<SignUpService>().StartAsync("a@example.com", Password));
    }

    [Theory]
    [InlineData("Portal:RequireHttps", "false", "HTTPS")]
    [InlineData("Portal:Smtp:Password", "", "mailbox")]
    [InlineData("Portal:Turnstile:SecretKey", "", "robot")]
    public void An_open_sign_up_does_not_start_without_its_protections(string setting, string value, string missing)
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationManager { [setting] = "x", ["Portal:SignUpOpen"] = "true" };
        var smtp = new SmtpOptions { Host = "h", User = "u", Password = setting.Contains("Smtp", StringComparison.Ordinal) ? value : "p" };
        var turnstile = new TurnstileOptions { SiteKey = "k", SecretKey = setting.Contains("Turnstile", StringComparison.Ordinal) ? value : "s" };
        var https = !setting.EndsWith("RequireHttps", StringComparison.Ordinal);
        Should.Throw<InvalidOperationException>(() => SignUpOptions.From(config, smtp, turnstile, https)).Message.ShouldContain(missing);
        SignUpOptions.From(config, new SmtpOptions { Host = "h", User = "u", Password = "p" }, new TurnstileOptions { SiteKey = "k", SecretKey = "s" }, true)
            .Open.ShouldBeTrue();
    }

    [Fact]
    public async Task Owner_signs_up_by_email_sets_up_the_authenticator_and_links_a_device()
    {
        var mails = new Mailbox();
        await using var portal = OpenPortal(mails);
        var client = Client(portal);
        var email = NewEmail();

        var sent = await StartAsync(client, email);
        PathOf(sent).ShouldBe("/signup/code");
        var mail = await mails.NextAsync(email);
        var code = Code(mail);
        var codePage = await client.GetStringAsync("/signup/code");
        codePage.ShouldContain(email);
        var verified = await PostFormAsync(client, "/signup/code", codePage, "signupcode", new() { ["Input.Code"] = code });
        PathOf(verified).ShouldBe("/setup");
        (await mails.NextAsync("admin@example.com")).Text.ShouldContain(email);

        // Nothing but first setup opens before the authenticator is on.
        PathOf(await client.GetAsync("/")).ShouldBe("/login");
        PathOf(await client.GetAsync("/link")).ShouldBe("/login");
        var setup = await client.GetStringAsync("/setup");
        setup.ShouldNotContain("New password");
        var done = await PostFormAsync(client, "/setup", setup, "setup", new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(portal, email) });
        PathOf(done).ShouldBe("/");

        // No business yet: every page leads to the link code.
        PathOf(await client.GetAsync("/")).ShouldBe("/link");
        PathOf(await client.GetAsync("/devices")).ShouldBe("/link");
        PathOf(await client.GetAsync("/reports/monthly.csv?month=2026-12")).ShouldBe("/link");
        var link = await client.GetStringAsync("/link");
        link.ShouldContain("Free trial");
        var withCode = await PostFormAsync(client, "/link", link, "link", []);
        withCode.StatusCode.ShouldBe(HttpStatusCode.OK);
        CodeShown().IsMatch(await withCode.Content.ReadAsStringAsync()).ShouldBeTrue();

        // What the API does when the device types the code.
        var account = await LinkedByDeviceAsync(email, "My sari-sari");
        account.PlanCode.ShouldBe("TRIAL");
        PathOf(await client.GetAsync("/link")).ShouldBe("/");
        var home = await client.GetStringAsync("/");
        home.ShouldContain("My sari-sari");
        (await client.GetStringAsync("/devices")).ShouldContain("Free trial");

        // Next time: password and code, straight to the business.
        var again = Client(portal);
        var login = await PostFormAsync(again, "/login", await again.GetStringAsync("/login"), "login",
            new() { ["Input.Email"] = email, ["Input.Password"] = Password, ["cf-turnstile-response"] = "human" });
        PathOf(login).ShouldBe("/login/code");
        await PostFormAsync(again, "/login/code", await again.GetStringAsync("/login/code"), "code", new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(portal, email) });
        (await again.GetStringAsync("/")).ShouldContain("My sari-sari");
    }

    [Fact]
    public async Task Address_with_an_account_gets_the_same_page_and_an_email_that_says_so()
    {
        var mails = new Mailbox();
        await using var portal = OpenPortal(mails);
        var email = await PortalSetupTests.CreateUserAsync(portal);
        var stranger = Client(portal);

        PathOf(await StartAsync(stranger, email)).ShouldBe("/signup/code");
        var mail = await mails.NextAsync(email);
        mail.Subject.ShouldContain("already have");
        Regex.IsMatch(mail.Text, @"\b\d{6}\b").ShouldBeFalse();
        var known = await stranger.GetStringAsync("/signup/code");

        var other = Client(portal);
        var fresh = NewEmail();
        await StartAsync(other, fresh);
        Neutral(await other.GetStringAsync("/signup/code"), fresh).ShouldBe(Neutral(known, email));

        var tried = await PostFormAsync(stranger, "/signup/code", known, "signupcode", new() { ["Input.Code"] = "123456" });
        (await tried.Content.ReadAsStringAsync()).ShouldContain("not right");
        await using var db = PortalFactory.OpenAll(portal);
        (await db.Accounts.CountAsync(a => a.OwnerEmail == email)).ShouldBe(0);
    }

    [Fact]
    public async Task Five_wrong_codes_end_a_code_and_an_address_gets_few_emails()
    {
        var mails = new Mailbox();
        await using var portal = OpenPortal(mails);
        var client = Client(portal);
        var email = NewEmail();
        await StartAsync(client, email);
        var right = Code(await mails.NextAsync(email));
        var wrong = right == "000000" ? "000001" : "000000";
        var page = await client.GetStringAsync("/signup/code");
        for (var i = 0; i < 5; i++)
        {
            (await TryAsync(wrong)).ShouldContain("not right");
        }

        (await TryAsync(right)).ShouldContain("Send a new one");

        await ResendAsync();
        var second = Code(await mails.NextAsync(email));
        await ResendAsync();
        await mails.NextAsync(email);
        await ResendAsync(); // the fourth within the hour stays away
        await StartAsync(Client(portal), email); // also from another browser
        await Task.Delay(500);
        mails.Count(email).ShouldBe(0);
        if (second != right)
        {
            (await TryAsync(second)).ShouldContain("not right"); // only the newest code works
        }

        async Task<string> TryAsync(string code) =>
            await (await PostFormAsync(client, "/signup/code", page, "signupcode", new() { ["Input.Code"] = code })).Content.ReadAsStringAsync();

        async Task ResendAsync() => (await PostFormAsync(client, "/signup/code", page, "resend", [])).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Sign_up_needs_the_terms_and_the_robot_check()
    {
        var mails = new Mailbox();
        await using var portal = OpenPortal(mails);
        var client = Client(portal);
        var page = await client.GetStringAsync("/signup");
        page.ShouldContain("data-sitekey=\"test-site-key\"");
        (await client.GetAsync("/signup")).Headers.GetValues("Content-Security-Policy").Single().ShouldContain("script-src 'self' https://challenges.cloudflare.com;");
        var fields = new Dictionary<string, string> { ["Input.Email"] = NewEmail(), ["Input.Password"] = Password };

        (await BodyAsync(fields)).ShouldContain("Accept the terms");
        fields["terms"] = "yes";
        (await BodyAsync(fields)).ShouldContain("not a robot");
        fields["cf-turnstile-response"] = "human";
        fields["Input.Password"] = "short";
        (await BodyAsync(fields)).ShouldContain("at least 12");
        mails.Count(fields["Input.Email"]).ShouldBe(0);
        (await client.GetStringAsync("/terms")).ShouldContain("not an invoice");
        (await client.GetStringAsync("/privacy")).ShouldContain("RA 10173");

        async Task<string> BodyAsync(Dictionary<string, string> f) =>
            await (await PostFormAsync(client, "/signup", page, "signup", new(f))).Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Owner_signs_up_with_Google_and_can_come_back_to_finish_setup()
    {
        var mails = new Mailbox();
        await using var portal = OpenPortal(mails);
        var client = Client(portal);
        var (email, sub) = (NewEmail(), Guid.NewGuid().ToString("N"));
        await GoogleAsync(client, sub, email, verified: false);
        (await client.GetStringAsync("/signup/google/done")).ShouldContain("verified this account");

        await GoogleAsync(client, sub, email);
        var page = await client.GetStringAsync("/signup/google/done");
        page.ShouldContain(email);
        (await (await PostFormAsync(client, "/signup/google/done", page, "signupgoogle", [])).Content.ReadAsStringAsync()).ShouldContain("Accept the terms");
        PathOf(await PostFormAsync(client, "/signup/google/done", page, "signupgoogle", new() { ["terms"] = "yes" })).ShouldBe("/setup");

        // Left before the authenticator was set up: signing in with Google goes on there.
        var later = Client(portal);
        await GoogleAsync(later, sub, email);
        (await later.GetStringAsync("/login/google/done")).ShouldContain("url=setup");
        var setup = await later.GetStringAsync("/setup");
        PathOf(await PostFormAsync(later, "/setup", setup, "setup", new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(portal, email) })).ShouldBe("/");
        PathOf(await later.GetAsync("/")).ShouldBe("/link");

        // The same address again: told to sign in, no second account.
        var twice = Client(portal);
        await GoogleAsync(twice, sub, email);
        var refused = await PostFormAsync(twice, "/signup/google/done", await twice.GetStringAsync("/signup/google/done"), "signupgoogle", new() { ["terms"] = "yes" });
        (await refused.Content.ReadAsStringAsync()).ShouldContain("already has a TindahanMate account");
        await using var db = PortalFactory.OpenAll(portal);
        (await db.Accounts.CountAsync(a => a.OwnerEmail == email)).ShouldBe(1);
    }

    [Fact]
    public async Task Old_sign_ups_are_removed_and_the_server_owner_hears_once_of_a_trial_that_ends()
    {
        var mails = new Mailbox();
        await using var portal = OpenPortal(mails);
        var email = NewEmail();
        await StartAsync(Client(portal), email);
        await using var scope = portal.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<SignUpService>();
        await service.HousekeepAsync();
        (await db.SignUps.CountAsync(s => s.Email == email)).ShouldBe(1);
        await db.SignUps.Where(s => s.Email == email).ExecuteUpdateAsync(u => u.SetProperty(s => s.CreatedAt, DateTimeOffset.UtcNow.AddHours(-25)));

        var ending = NewEmail();
        await using (var all = PortalFactory.OpenAll(portal))
        {
            all.Accounts.Add(new() { Id = Guid.CreateVersion7(), PlanCode = "TRIAL", OwnerEmail = ending, CreatedAt = DateTimeOffset.UtcNow, EndsAt = DateTimeOffset.UtcNow.AddDays(3) });
            await all.SaveChangesAsync();
        }

        await service.HousekeepAsync();
        await service.HousekeepAsync();
        (await db.SignUps.CountAsync(s => s.Email == email)).ShouldBe(0);
        (await mails.NextAsync("admin@example.com")).Text.ShouldContain(ending);
        await Task.Delay(300);
        mails.Count("admin@example.com").ShouldBe(0);
    }

    [Fact]
    public async Task Too_many_forms_from_one_address_are_refused()
    {
        await using var portal = factory.WithWebHostBuilder(b => b.UseSetting("Portal:Limits:SignInPer5Minutes", "3"));
        var client = portal.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var page = await client.GetStringAsync("/login");
        for (var i = 0; i < 3; i++)
        {
            (await SendAsync()).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var refused = await SendAsync();
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        refused.Headers.RetryAfter.ShouldNotBeNull();
        (await client.GetAsync("/login")).StatusCode.ShouldBe(HttpStatusCode.OK);

        Task<HttpResponseMessage> SendAsync() =>
            PostFormAsync(client, "/login", page, "login", new() { ["Input.Email"] = "nobody@example.com", ["Input.Password"] = "wrong wrong wrong" });
    }

    [Theory]
    [InlineData("{\"success\":true,\"action\":\"signup\"}", true)]
    [InlineData("{\"success\":true,\"action\":\"login\"}", false)]
    [InlineData("{\"success\":false,\"error-codes\":[\"timeout-or-duplicate\"]}", false)]
    [InlineData("not json", false)]
    [InlineData(null, false)]
    public async Task Robot_check_asks_Cloudflare_and_fails_closed(string? answer, bool passed)
    {
        using var client = new HttpClient(new Answers(answer));
        var check = new TurnstileCheck(client, new TurnstileOptions { SiteKey = "k", SecretKey = "s" }, NullLogger<TurnstileCheck>.Instance);
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.ContentType = "application/x-www-form-urlencoded";
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("cf-turnstile-response=token"));
        (await check.PassedAsync(http, "signup")).ShouldBe(passed);
    }

    [Fact]
    public async Task Link_page_offers_only_installers_that_are_there()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        var downloads = new AppDownloads(new Microsoft.Extensions.Configuration.ConfigurationManager { ["Portal:UpdatesPath"] = folder });
        (await downloads.ReadAsync()).ShouldBeEmpty();
        await File.WriteAllTextAsync(Path.Combine(folder, "app.apk"), "x");
        await File.WriteAllTextAsync(Path.Combine(folder, "manifest.json"), """
            {"schema":1,"releases":{"android":{"version":"0.23.0","file":"app.apk","sha256":"0","size":1},
             "windows":{"version":"0.23.0","file":"https://elsewhere.example/setup.exe","sha256":"0","size":1}}}
            """);
        (await downloads.ReadAsync()).ShouldBe([new AppDownload("android", "Android phone or POS terminal", "0.23.0", "app.apk", 1, "0")]);
        Directory.Delete(folder, true);
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1:2:aaaa::1", "20010DB800010002")]
    [InlineData("2001:db8:1:2:bbbb::9", "20010DB800010002")]
    public void Addresses_of_one_connection_count_together(string address, string key) =>
        PortalRateLimits.Client(IPAddress.Parse(address)).ShouldBe(key);

    /// <summary>"__Host-": another site of the same domain, such as the customers' ordering page, can't set one of these (docs/SPRINT-48.md).</summary>
    [Fact]
    public async Task Over_https_the_cookies_belong_to_this_exact_address_and_other_names_are_refused()
    {
        await using var portal = OpenPortal(new Mailbox()).WithWebHostBuilder(b => b.UseSetting("AllowedHosts", "localhost;pos.test.example"));
        var client = Client(portal);
        var page = await client.GetAsync("/signup");
        page.Headers.GetValues("Set-Cookie").ShouldContain(c => c.StartsWith("__Host-tm_portal_form=", StringComparison.Ordinal) && c.Contains("path=/;", StringComparison.Ordinal) && c.Contains("secure", StringComparison.Ordinal));
        var started = await StartAsync(client, NewEmail());
        started.Headers.GetValues("Set-Cookie").ShouldContain(c => c.StartsWith("__Host-tm_signup=", StringComparison.Ordinal));

        using var elsewhere = new HttpRequestMessage(HttpMethod.Get, "https://order.test.example/login");
        (await client.SendAsync(elsewhere)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private WebApplicationFactory<Program> OpenPortal(Mailbox mails) => factory.WithWebHostBuilder(b =>
    {
        foreach (var (key, value) in new Dictionary<string, string>
        {
            ["Portal:RequireHttps"] = "true", ["Portal:SignUpOpen"] = "true", ["Portal:AdminEmail"] = "admin@example.com", ["Portal:SignUpMailsPerDay"] = "1000",
            ["Portal:Smtp:User"] = "sender@example.com", ["Portal:Smtp:Password"] = "test",
            ["Portal:Turnstile:SiteKey"] = "test-site-key", ["Portal:Turnstile:SecretKey"] = "test-secret",
            ["Portal:Google:ClientId"] = "test-client.apps.googleusercontent.com", ["Portal:Google:ClientSecret"] = "test-secret",
        })
        {
            b.UseSetting(key, value);
        }

        b.ConfigureTestServices(s =>
        {
            s.AddSingleton<IMailSender>(mails);
            s.AddSingleton<IHumanCheck, FakeCheck>();
            s.AddSingleton<IStartupFilter, PortalGoogleTests.FakeGoogleAnswer>();
        });
    });

    private static HttpClient Client(WebApplicationFactory<Program> portal) => portal.CreateClient(
        new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

    private static string NewEmail() => $"o{Guid.NewGuid():N}@example.com";

    private static async Task<HttpResponseMessage> StartAsync(HttpClient client, string email) =>
        await PostFormAsync(client, "/signup", await client.GetStringAsync("/signup"), "signup",
            new() { ["Input.Email"] = email, ["Input.Password"] = Password, ["terms"] = "yes", ["cf-turnstile-response"] = "human" });

    private static async Task GoogleAsync(HttpClient client, string sub, string email, bool verified = true) =>
        (await client.GetAsync($"/test/google?sub={sub}&email={Uri.EscapeDataString(email)}&verified={verified}")).StatusCode.ShouldBe(HttpStatusCode.OK);

    private async Task<Infrastructure.Postgres.Persistence.Records.CloudAccountRecord> LinkedByDeviceAsync(string email, string business)
    {
        await using var db = factory.OpenAll();
        var now = DateTimeOffset.UtcNow;
        var account = await db.Accounts.SingleAsync(a => a.OwnerEmail == email);
        (await db.ActivationCodes.CountAsync(c => c.AccountId == account.Id)).ShouldBe(1);
        var tenant = new Tenant(Guid.CreateVersion7(), "T" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), business, now);
        db.AddRange(tenant, new Branch(Guid.CreateVersion7(), tenant.Id, "MAIN", "Main store", null, now));
        await db.SaveChangesAsync();
        (await db.Database.SqlQuery<string>($"SELECT platform.start_account({account.Id}, {tenant.Id}, {Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")}, {now}) AS \"Value\"")
            .ToListAsync()).ShouldBe(["started"]);
        return account;
    }

    /// <summary>Posts one form of a page, found by its name (Blazor's _handler) .</summary>
    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string path, string page, string form, Dictionary<string, string> fields)
    {
        var body = Forms().Matches(page).Select(m => m.Value).Single(f => f.Contains($"value=\"{form}\"", StringComparison.Ordinal));
        return await PortalSetupTests.PostAsync(client, path, body, fields);
    }

    private static string PathOf(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return new Uri(new Uri("https://localhost"), response.Headers.Location!).AbsolutePath;
    }

    private static string Code(PortalMail mail) => Regex.Match(mail.Text, @"\b\d{6}\b").Value;

    /// <summary>The page without what differs for every visitor: the address and the antiforgery token.</summary>
    private static string Neutral(string page, string email) =>
        Regex.Replace(page.Replace(email, "EMAIL", StringComparison.Ordinal), "(value|content)=\"CfDJ[^\"]*\"|<!--.*?-->", string.Empty);

    [GeneratedRegex("<form.*?</form>", RegexOptions.Singleline)]
    private static partial Regex Forms();

    [GeneratedRegex("code-big\">[A-Z0-9]{4}-[A-Z0-9]{4}-[A-Z0-9]{4}<")]
    private static partial Regex CodeShown();

    private sealed class FakeCheck : IHumanCheck
    {
        public Task<bool> PassedAsync(HttpContext http, string action) => Task.FromResult(http.Request.Form["cf-turnstile-response"] == "human");
    }

    private sealed class Mailbox : IMailSender
    {
        private readonly ConcurrentDictionary<string, ConcurrentQueue<PortalMail>> _mails = new();

        public Task SendAsync(PortalMail mail, CancellationToken cancellationToken)
        {
            _mails.GetOrAdd(mail.To, _ => new()).Enqueue(mail);
            return Task.CompletedTask;
        }

        public int Count(string to) => _mails.TryGetValue(to, out var q) ? q.Count : 0;

        public async Task<PortalMail> NextAsync(string to)
        {
            for (var i = 0; i < 100; i++)
            {
                if (_mails.TryGetValue(to, out var q) && q.TryDequeue(out var mail))
                {
                    return mail;
                }

                await Task.Delay(50);
            }

            throw new TimeoutException("No email to " + to);
        }
    }

    private sealed class Answers(string? body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => body is null
            ? throw new HttpRequestException("offline")
            : Task.FromResult(new HttpResponseMessage { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
