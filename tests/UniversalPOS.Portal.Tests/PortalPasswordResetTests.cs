using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Admin.Portal;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>"Forgot your password?" on the sign-in page (docs/SPRINT-22.md).</summary>
[Collection(PortalCollection.Name)]
public sealed partial class PortalPasswordResetTests(PortalFactory factory)
{
    private const string OldPassword = "temporary password 1"; // from PortalSetupTests.CreateUserAsync
    private const string NewPassword = "a brand new password";

    [Fact]
    public async Task Owner_gets_a_link_chooses_a_password_and_still_needs_the_authenticator_code()
    {
        var mails = new Mailbox();
        await using var portal = OpenPortal(mails);
        var email = await PortalSetupTests.CreateUserAsync(portal);
        await PortalSetupTests.FinishSetupAsync(portal, email);
        var open = Client(portal);
        await SignInAsync(open, email, OldPassword);
        await PostAsync(open, "/login/code", new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(portal, email) });
        (await open.GetAsync("/")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var client = Client(portal);
        for (var i = 0; i < 5; i++)
        {
            await PostAsync(client, "/login", new() { ["Input.Email"] = email, ["Input.Password"] = "wrong wrong wrong" });
        }

        (await client.GetStringAsync("/login")).ShouldContain("href=\"forgot\"");
        await AskAsync(client, email.ToUpperInvariant());
        var mail = await mails.NextAsync(email);
        mail.Text.ShouldContain("https://portal.example.com/reset?");
        var link = LinkOf(mail);

        // Mail programs open links by themselves: that uses nothing up.
        (await client.GetStringAsync(link)).ShouldContain(email);
        (await BodyAsync(await PostAsync(client, link, Passwords("short")))).ShouldContain("at least 12");
        (await BodyAsync(await PostAsync(client, link, new() { ["Input.Password"] = NewPassword, ["Input.Confirm"] = "something else 12" }))).ShouldContain("not the same");
        var page = await client.GetStringAsync(link);
        var saved = await PostAsync(client, link, Passwords(NewPassword));
        PathOf(saved).ShouldBe("/login");
        (await client.GetStringAsync("/login?reset=done")).ShouldContain("new password is saved");
        (await mails.NextAsync(email)).Subject.ShouldContain("was changed");

        // Used up, also for a page that was still open.
        (await client.GetStringAsync(link)).ShouldContain("link doesn't work");
        (await BodyAsync(await PortalSetupTests.PostAsync(client, link, page, Passwords("an attackers password")))).ShouldContain("link doesn't work");

        // The session with the old password is out, the lock is gone, and the code is still asked.
        PathOf(await open.GetAsync("/")).ShouldBe("/login");
        (await SignInAsync(client, email, OldPassword)).StatusCode.ShouldBe(HttpStatusCode.OK);
        PathOf(await SignInAsync(client, email, NewPassword)).ShouldBe("/login/code");
        PathOf(await client.GetAsync("/")).ShouldBe("/login");
        await PostAsync(client, "/login/code", new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(portal, email) });
        (await client.GetAsync("/")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Page_does_not_tell_whether_an_address_has_an_account()
    {
        var mails = new Mailbox();
        await using var portal = OpenPortal(mails);
        var client = Client(portal);
        var email = await PortalSetupTests.CreateUserAsync(portal);
        var nobody = $"n{Guid.NewGuid():N}@example.com";

        var unknown = await AskAsync(client, nobody);
        var known = await AskAsync(client, email);
        unknown.Replace(nobody, "EMAIL", StringComparison.Ordinal).ShouldBe(known.Replace(email, "EMAIL", StringComparison.Ordinal));
        await mails.NextAsync(email); // asked for later, so the unknown one was already looked at
        mails.Count(nobody).ShouldBe(0);
    }

    [Fact]
    public async Task An_address_gets_three_emails_an_hour_and_every_link_ends_with_the_first_change()
    {
        var mails = new Mailbox();
        await using var portal = OpenPortal(mails);
        var client = Client(portal);
        var email = await PortalSetupTests.CreateUserAsync(portal);
        for (var i = 0; i < 4; i++)
        {
            await AskAsync(client, email);
        }

        var other = await PortalSetupTests.CreateUserAsync(portal);
        await AskAsync(client, other);
        await mails.NextAsync(other); // the fourth was handled before this one
        var links = new[] { await mails.NextAsync(email), await mails.NextAsync(email), await mails.NextAsync(email) }.Select(LinkOf).ToArray();
        mails.Count(email).ShouldBe(0);

        PathOf(await PostAsync(client, links[2], Passwords(NewPassword))).ShouldBe("/login");
        (await client.GetStringAsync(links[0])).ShouldContain("link doesn't work");

        // Never finished first setup: the link's password is their own, so only the authenticator is left.
        PathOf(await SignInAsync(client, email, NewPassword)).ShouldBe("/setup");
        (await client.GetStringAsync("/setup")).ShouldNotContain("New password");
    }

    [Fact]
    public async Task Links_end_and_belong_to_one_owner()
    {
        var mails = new Mailbox();
        await using var portal = OpenPortal(mails, s => s.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromSeconds(4)));
        PasswordResetService.LinkLife.ShouldBe(TimeSpan.FromHours(1));
        var client = Client(portal);
        var (email, other) = (await PortalSetupTests.CreateUserAsync(portal), await PortalSetupTests.CreateUserAsync(portal));
        await AskAsync(client, email);
        var link = LinkOf(await mails.NextAsync(email));
        (await client.GetStringAsync(link)).ShouldContain(email);
        await using (var scope = portal.Services.CreateAsyncScope())
        {
            var id = (await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByEmailAsync(other))!.Id;
            (await client.GetStringAsync(Regex.Replace(link, "user=[0-9a-f]+", $"user={id:N}"))).ShouldContain("link doesn't work");
        }

        foreach (var bad in new[] { "/reset", "/reset?user=x&code=y", link + "x!", "/reset?user=&code=" })
        {
            (await client.GetStringAsync(bad)).ShouldContain("link doesn't work");
        }

        await Task.Delay(TimeSpan.FromSeconds(4.5));
        (await client.GetStringAsync(link)).ShouldContain("link doesn't work");
    }

    [Fact]
    public async Task An_unproved_address_without_an_authenticator_gets_no_link()
    {
        var mails = new Mailbox();
        await using var portal = OpenPortal(mails);
        var client = Client(portal);
        var (email, other) = (await PortalSetupTests.CreateUserAsync(portal), await PortalSetupTests.CreateUserAsync(portal));
        await using (var scope = portal.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>().Users.Where(u => u.Email == email)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.EmailConfirmed, false));
        }

        await AskAsync(client, email);
        await AskAsync(client, other);
        await mails.NextAsync(other);
        mails.Count(email).ShouldBe(0);
    }

    [Fact]
    public async Task Without_a_mailbox_the_page_says_whom_to_write_to()
    {
        var page = await Client(factory).GetStringAsync("/forgot");
        page.ShouldContain("possupport@fourseventechnology.com");
        page.ShouldNotContain("<form");
    }

    private WebApplicationFactory<Program> OpenPortal(Mailbox mails, Action<IServiceCollection>? more = null) => factory.WithWebHostBuilder(b =>
    {
        b.UseSetting("Portal:Smtp:Host", "mail.example.com");
        b.UseSetting("Portal:Smtp:User", "sender@example.com");
        b.UseSetting("Portal:Smtp:Password", "test");
        b.UseSetting("Portal:PublicUrl", "https://portal.example.com/");
        b.UseSetting("Portal:SignUpMailsPerDay", "1000");
        b.ConfigureTestServices(s =>
        {
            s.AddSingleton<IMailSender>(mails);
            s.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
            more?.Invoke(s);
        });
    });

    private static HttpClient Client(WebApplicationFactory<Program> portal) => portal.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<string> AskAsync(HttpClient client, string email)
    {
        var body = await BodyAsync(await PostAsync(client, "/forgot", new() { ["Input.Email"] = email }));
        body.ShouldContain("Check your email");
        return Regex.Replace(body, "<!--.*?-->", string.Empty);
    }

    private static Task<HttpResponseMessage> SignInAsync(HttpClient client, string email, string password) =>
        PostAsync(client, "/login", new() { ["Input.Email"] = email, ["Input.Password"] = password });

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, Dictionary<string, string> fields) =>
        await PortalSetupTests.PostAsync(client, path, await client.GetStringAsync(path), fields);

    private static Dictionary<string, string> Passwords(string password) => new() { ["Input.Password"] = password, ["Input.Confirm"] = password };

    private static async Task<string> BodyAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private static string PathOf(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return new Uri(new Uri("http://localhost"), response.Headers.Location!).AbsolutePath;
    }

    private static string LinkOf(PortalMail mail) => new Uri(Link().Match(mail.Text).Value).PathAndQuery;

    [GeneratedRegex(@"https://\S+/reset\?\S+")]
    private static partial Regex Link();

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
            for (var i = 0; i < 200; i++)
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
}
