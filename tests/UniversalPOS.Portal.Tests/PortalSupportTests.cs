using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Admin.Portal;
using UniversalPOS.Application.Devices;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>Sprint 16, the owner's side: links from the provider, and allowing or refusing a look at the records.</summary>
[Collection(PortalCollection.Name)]
public sealed class PortalSupportTests(PortalFactory factory)
{
    private const string Password = "a long sentence of mine";

    [Fact]
    public async Task New_owner_chooses_a_password_with_the_link_once_and_must_set_up_the_authenticator()
    {
        var (email, code, _) = await InviteAsync();
        var client = Client();
        var page = await client.GetStringAsync("/welcome?code=" + code);
        page.ShouldContain(email);
        (await client.GetStringAsync("/welcome?code=" + code)).ShouldContain(email); // opening it uses nothing up

        (await (await SaveAsync(client, code, page, terms: false)).Content.ReadAsStringAsync()).ShouldContain("Accept the terms");
        var saved = await SaveAsync(client, code, page);
        saved.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        saved.Headers.Location!.ToString().ShouldEndWith("setup");
        (await client.GetAsync("/devices")).StatusCode.ShouldBe(HttpStatusCode.Redirect); // password only: no page yet
        (await client.GetAsync("/setup")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await Client().GetStringAsync("/welcome?code=" + code)).ShouldContain("This link doesn't work");
        (await SaveAsync(client, code, page)).StatusCode.ShouldBe(HttpStatusCode.BadRequest); // a form left open: nothing to send it to
    }

    [Fact]
    public async Task Links_that_ended_or_that_the_provider_saw_before_there_were_records_do_not_open()
    {
        var (_, ended, _) = await InviteAsync(expires: DateTimeOffset.UtcNow.AddMinutes(-1));
        var (_, seen, _) = await InviteAsync(tenantOf: await PortalSetupTests.CreateUserAsync(factory));
        foreach (var code in new[] { ended, seen, "x", CloudSecrets.NewToken(), string.Empty })
        {
            (await Client().GetStringAsync("/welcome?code=" + code)).ShouldContain("This link doesn't work");
        }
    }

    [Fact]
    public async Task Reset_is_emailed_to_the_owner_and_replaces_password_authenticator_google_and_sessions()
    {
        var mails = new Outbox();
        await using var portal = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Portal:Smtp:Host", "h").UseSetting("Portal:Smtp:User", "u@example.com").UseSetting("Portal:Smtp:Password", "p");
            b.ConfigureTestServices(s => s.AddSingleton<IMailSender>(mails));
        });
        var owner = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, owner);
        var (_, _, invite) = await InviteAsync(tenantOf: owner, resetOf: owner);
        string stamp;
        await using (var scope = factory.Scope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
            var user = (await users.FindByEmailAsync(owner))!;
            (await users.AddLoginAsync(user, new UserLoginInfo("Google", "g-" + owner, "Google"))).Succeeded.ShouldBeTrue();
            stamp = user.SecurityStamp!;
        }

        mails.Fail = true;
        await SendAsync(portal);
        (await RowAsync(invite)).SentAt.ShouldBeNull();
        mails.Fail = false;
        await SendAsync(portal);
        await SendAsync(portal); // sent once
        var mail = mails.Sent.Where(m => m.To == owner).ShouldHaveSingleItem();
        (await RowAsync(invite)).SentAt.ShouldNotBeNull();
        var code = mail.Text.Split("welcome?code=")[1].Split('\n')[0].Trim();

        var client = Client();
        var page = await client.GetStringAsync("/welcome?code=" + code);
        await using (var before = factory.Scope()) // until the link is used the old sign-in works
        {
            var users = before.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
            (await users.CheckPasswordAsync((await users.FindByEmailAsync(owner))!, "temporary password 1")).ShouldBeTrue();
        }

        (await SaveAsync(client, code, page)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await using var after = factory.Scope();
        var manager = after.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
        var now = (await manager.FindByEmailAsync(owner))!;
        (await manager.CheckPasswordAsync(now, Password)).ShouldBeTrue();
        (await manager.GetLoginsAsync(now)).ShouldBeEmpty();
        (now.TwoFactorEnabled, now.MustFinishSetup, now.SecurityStamp == stamp).ShouldBe((false, true, false));
    }

    [Fact]
    public async Task Owner_allows_stops_and_refuses_and_every_page_says_so()
    {
        var (client, tenant) = await SignedInAsync();
        (await client.GetStringAsync("/support-access")).ShouldContain("Closed. Nobody at your provider can see your records.");
        (await client.GetStringAsync("/devices")).ShouldNotContain("Your provider asks");

        var visit = await AskAsync(tenant, "Total of <b>Tuesday</b> looks wrong");
        (await client.GetStringAsync("/devices")).ShouldContain("Your provider asks to look at your reports");
        var page = await client.GetStringAsync("/support-access");
        page.ShouldContain("Total of &lt;b&gt;Tuesday&lt;/b&gt; looks wrong");
        (await PostAsync(client, page, "answer", visit, "allow")).ShouldContain("Allowed for 1 hour");
        (await client.GetStringAsync("/devices")).ShouldContain("Your provider can see your reports now");
        var row = await VisitAsync(visit);
        row.Allowed.ShouldBe(true);
        (row.OpenUntil!.Value - DateTimeOffset.UtcNow).ShouldBeInRange(TimeSpan.FromMinutes(58), TimeSpan.FromMinutes(60));

        (await PostAsync(client, await client.GetStringAsync("/support-access"), "stop", visit)).ShouldContain("Stopped. Your records are closed.");
        (await VisitAsync(visit)).EndedBy.ShouldBe("owner");

        var second = await AskAsync(tenant, "again");
        (await PostAsync(client, await client.GetStringAsync("/support-access"), "answer", second, "refuse")).ShouldContain("Refused");
        (await PostAsync(client, page, "answer", second, "allow")).ShouldContain("no longer waiting"); // no second thoughts on a refused one
        (await VisitAsync(second)).Allowed.ShouldBe(false);
    }

    [Fact]
    public async Task An_owner_can_not_see_or_answer_another_business_request()
    {
        var (client, tenant) = await SignedInAsync();
        var (_, other) = await SignedInAsync();
        var mine = await AskAsync(tenant, "mine");
        var theirs = await AskAsync(other, "their secret reason");
        var page = await client.GetStringAsync("/support-access");
        page.ShouldNotContain("their secret reason");
        (await PostAsync(client, page, "answer", theirs, "allow")).ShouldContain("no longer waiting");
        (await VisitAsync(theirs)).AnsweredAt.ShouldBeNull();
        (await VisitAsync(mine)).AnsweredAt.ShouldBeNull();
    }

    private HttpClient Client() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, string code, string page, bool terms = true)
    {
        var fields = new Dictionary<string, string> { ["Input.Password"] = Password, ["Input.Confirm"] = Password };
        if (terms)
        {
            fields["terms"] = "yes";
        }

        return PortalSetupTests.PostAsync(client, "/welcome?code=" + code, page, fields);
    }

    private static async Task<string> PostAsync(HttpClient client, string page, string form, Guid visit, string? answer = null)
    {
        var fields = new Dictionary<string, string>();
        if (answer is not null)
        {
            fields["answer"] = answer;
        }

        // The page's own hidden fields are kept; the visit's id is what this test says.
        page = System.Text.RegularExpressions.Regex.Replace(page, "<input type=\"hidden\" name=\"(visit|_handler)\"[^>]*>", string.Empty);
        fields["_handler"] = form;
        fields["visit"] = visit.ToString();
        return await (await PortalSetupTests.PostAsync(client, "/support-access", page, fields)).Content.ReadAsStringAsync();
    }

    private async Task<(HttpClient Client, Guid Tenant)> SignedInAsync()
    {
        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        var client = Client();
        await PortalSetupTests.PostAsync(client, "/login", await client.GetStringAsync("/login"), new() { ["Input.Email"] = email, ["Input.Password"] = "temporary password 1" });
        (await PortalSetupTests.PostAsync(client, "/login/code", await client.GetStringAsync("/login/code"),
            new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(factory, email) })).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return (client, await TenantAsync(email));
    }

    private async Task<Guid> TenantAsync(string email)
    {
        await using var db = Identity();
        return (await db.Users.SingleAsync(u => u.Email == email)).TenantId!.Value;
    }

    private async Task<Guid> AskAsync(Guid tenant, string reason)
    {
        await using var db = factory.OpenAll();
        var now = DateTimeOffset.UtcNow;
        var visit = new CloudSupportVisitRecord { Id = Guid.CreateVersion7(), TenantId = tenant, Reason = reason, RequestedBy = "Provider", RequestedAt = now, RequestEndsAt = now.AddDays(3) };
        db.Add(visit);
        await db.SaveChangesAsync();
        return visit.Id;
    }

    private async Task<CloudSupportVisitRecord> VisitAsync(Guid id)
    {
        await using var db = factory.OpenAll();
        return await db.SupportVisits.SingleAsync(v => v.Id == id);
    }

    private async Task<PortalOwnerInvite> RowAsync(Guid id)
    {
        await using var db = Identity();
        return await db.OwnerInvites.SingleAsync(v => v.Id == id);
    }

    /// <summary>What the provider's database functions write (checked in ProviderSeparationTests).</summary>
    private async Task<(string Email, string Code, Guid Id)> InviteAsync(DateTimeOffset? expires = null, string? tenantOf = null, string? resetOf = null)
    {
        var now = DateTimeOffset.UtcNow;
        var email = resetOf ?? $"new{Guid.NewGuid():N}@example.com";
        var account = new CloudAccountRecord { Id = Guid.CreateVersion7(), PlanCode = "TRIAL", OwnerEmail = email, CreatedAt = now, TenantId = tenantOf is null ? null : await TenantAsync(tenantOf) };
        await using (var db = factory.OpenAll())
        {
            db.Add(account);
            await db.SaveChangesAsync();
        }

        var code = CloudSecrets.NewToken();
        await using var identity = Identity();
        var invite = new PortalOwnerInvite
        {
            Id = Guid.CreateVersion7(), AccountId = account.Id, Email = email, ByEmail = resetOf is not null, CodeHash = resetOf is null ? CloudSecrets.Hash(code) : null,
            UserId = resetOf is null ? null : (await identity.Users.SingleAsync(u => u.Email == resetOf)).Id, CreatedAt = now, ExpiresAt = expires ?? now.AddDays(3),
        };
        identity.Add(invite);
        await identity.SaveChangesAsync();
        return (email, code, invite.Id);
    }

    private PortalIdentityDbContext Identity() => new(new DbContextOptionsBuilder<PortalIdentityDbContext>()
        .UseNpgsql(factory.Services.GetRequiredService<IConfiguration>()["Test:AllAccounts"]).UseSnakeCaseNamingConvention().Options);

    private static async Task SendAsync(WebApplicationFactory<Program> portal)
    {
        await using var scope = portal.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OwnerInviteService>().SendWaitingAsync();
    }

    private sealed class Outbox : IMailSender
    {
        public bool Fail { get; set; }

        public List<PortalMail> Sent { get; } = [];

        public Task SendAsync(PortalMail mail, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new InvalidOperationException("no mail server");
            }

            Sent.Add(mail);
            return Task.CompletedTask;
        }
    }
}
