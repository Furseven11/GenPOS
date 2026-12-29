using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

[Collection(PortalCollection.Name)]
public sealed class PortalTests(PortalFactory factory)
{
    private sealed record Business(Guid TenantId, Guid StoreId, Guid DeviceId, string TenantCode, string StoreCode);

    private async Task<Business> SeedBusinessAsync(params decimal[] saleTotals)
    {
        await using var db = factory.OpenAll();
        var now = DateTimeOffset.UtcNow;
        var code = "T" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var tenant = new Tenant(Guid.CreateVersion7(), code, "Store " + code, now);
        var branch = new Branch(Guid.CreateVersion7(), tenant.Id, "MAIN", "Main store", null, now);
        var device = new Device(Guid.CreateVersion7(), branch, "Counter 1", DevicePlatform.Android, "0.21.0", now);
        db.AddRange(tenant, branch, device);
        db.Add(new DeviceCredential(Guid.CreateVersion7(), device.Id, tenant.Id, branch.Id, "key", "ES256", now));
        foreach (var (total, i) in saleTotals.Select((t, i) => (t, i)))
        {
            db.Sales.Add(new CloudSaleRecord
            {
                Id = Guid.CreateVersion7(), TenantId = tenant.Id, BranchId = branch.Id, DeviceId = device.Id, Number = $"S-{i}",
                OccurredAt = now.AddMinutes(-1 - i), Gross = total, Total = total, Vat = 0, LineCount = 1, InboxEventId = Guid.CreateVersion7(),
                VoidedAt = total < 0 ? now : null,
            });
        }

        await db.SaveChangesAsync();
        // negative amounts above mean "voided sale of that size"
        await db.Sales.Where(s => s.TenantId == tenant.Id && s.Total < 0).ExecuteUpdateAsync(u => u.SetProperty(s => s.Total, s => -s.Total));
        return new Business(tenant.Id, branch.Id, device.Id, code, "MAIN");
    }

    [Fact]
    public async Task Pages_need_sign_in_and_the_health_check_does_not()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        foreach (var path in new[] { "/", "/sales", "/devices", "/devices/parked", "/setup" })
        {
            var response = await client.GetAsync(path);
            response.StatusCode.ShouldBe(HttpStatusCode.Redirect, path);
            response.Headers.Location!.ToString().ShouldContain("/login");
        }

        (await client.GetAsync("/login")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/health")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var login = await client.GetAsync("/login");
        login.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("frame-ancestors 'none'");
    }

    /// <summary>Without this header Cloudflare turned the email addresses on live pages into links to its "Email Protection" page (Dec 29).</summary>
    [Theory]
    [InlineData("/login")]
    [InlineData("/forgot")]
    [InlineData("/terms")]
    [InlineData("/no-such-page")]
    public async Task Every_page_tells_Cloudflare_not_to_rewrite_email_addresses(string path)
    {
        var client = factory.CreateClient();
        var page = await client.GetAsync(path);
        page.Content.Headers.ContentType!.MediaType.ShouldBe("text/html");
        page.Headers.CacheControl!.NoTransform.ShouldBeTrue();
        page.Headers.CacheControl.NoStore.ShouldBe(path == "/login"); // what a page with a form sets itself is still there
        (await client.GetAsync("/favicon.svg")).Headers.CacheControl?.NoTransform.ShouldNotBe(true);
    }

    [Fact]
    public async Task Dashboard_counts_only_the_signed_in_business_and_leaves_voids_out()
    {
        var mine = await SeedBusinessAsync(100m, 250.50m, -40m);
        var other = await SeedBusinessAsync(9999m);
        await using var scope = factory.Scope(mine.TenantId);
        var dashboard = scope.ServiceProvider.GetRequiredService<PortalDashboardHandler>();

        var view = await dashboard.GetAsync(new PortalActor(Guid.NewGuid(), mine.TenantId), null, PortalPeriodKind.Today);
        view.NetSales.ShouldBe(350.50m);
        view.SalesCount.ShouldBe(2);
        view.VoidCount.ShouldBe(1);
        view.VoidAmount.ShouldBe(40m);
        view.ByDevice.Single().Id.ShouldBe(mine.DeviceId);

        // Asking for the other business's store from my account shows my business, all stores (the id is ignored).
        var sneaky = await dashboard.GetAsync(new PortalActor(Guid.NewGuid(), mine.TenantId), other.StoreId, PortalPeriodKind.Today);
        sneaky.Store.ShouldBeNull();
        sneaky.NetSales.ShouldBe(350.50m);
    }

    [Fact]
    public async Task Owner_can_block_only_their_own_devices_and_it_is_audited()
    {
        var mine = await SeedBusinessAsync();
        var other = await SeedBusinessAsync();
        await using var scope = factory.Scope(mine.TenantId);
        var devices = scope.ServiceProvider.GetRequiredService<PortalDevicesHandler>();
        var actor = new PortalActor(Guid.NewGuid(), mine.TenantId);

        await Should.ThrowAsync<PortalNotFoundException>(() => devices.BlockAsync(actor, other.DeviceId, "x"));
        await devices.BlockAsync(actor, mine.DeviceId, "phone lost");

        (await devices.ListAsync(actor)).Single().IsBlocked.ShouldBeTrue();
        var otherActor = new PortalActor(Guid.NewGuid(), other.TenantId);
        await using (var theirs = factory.Scope(other.TenantId))
        {
            (await theirs.ServiceProvider.GetRequiredService<PortalDevicesHandler>().ListAsync(otherActor)).Single().IsBlocked.ShouldBeFalse();
        }

        (await scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>().Audit.AsNoTracking().ToListAsync())
            .ShouldAllBe(a => a.TenantId == mine.TenantId); // an owner's own lines only
        await using var all = factory.OpenAll();
        var rows = await all.Database.SqlQuery<PortalAuditRecord>($"SELECT * FROM portal.audit_log").OrderBy(a => a.Id).ToListAsync();
        rows.ShouldContain(a => a.Action == "device.blocked" && a.TenantId == mine.TenantId);
        var prev = new string('0', 64);
        foreach (var r in rows)
        {
            r.PrevHash.ShouldBe(prev);
            r.Hash.ShouldBe(PortalAuditLog.HashOf(r.PrevHash, r.TenantId, r.UserId, r.Action, r.Detail, r.At));
            prev = r.Hash;
        }
    }

    [Fact]
    public async Task Join_codes_are_only_made_for_the_owners_own_stores()
    {
        var mine = await SeedBusinessAsync();
        var other = await SeedBusinessAsync();
        await using var scope = factory.Scope(mine.TenantId);
        var devices = scope.ServiceProvider.GetRequiredService<PortalDevicesHandler>();
        var actor = new PortalActor(Guid.NewGuid(), mine.TenantId);

        await Should.ThrowAsync<PortalNotFoundException>(() => devices.CreateJoinCodeAsync(actor, other.StoreId, 24, null));
        var created = await devices.CreateJoinCodeAsync(actor, mine.StoreId, 24, "Counter 2");
        created.Code.ShouldNotBeNullOrWhiteSpace();
        created.TenantCode.ShouldBe(mine.TenantCode);
        created.BranchCode.ShouldBe("MAIN");
    }

    [Fact]
    public async Task Authenticator_secret_is_stored_encrypted()
    {
        var mine = await SeedBusinessAsync();
        await using var scope = factory.Scope(mine.TenantId);
        var users = scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>();
        var user = new PortalUser { Id = Guid.CreateVersion7(), UserName = $"{mine.TenantCode}@example.com", Email = $"{mine.TenantCode}@example.com", TenantId = mine.TenantId };
        (await users.CreateAsync(user, "a long enough password")).Succeeded.ShouldBeTrue();
        await users.ResetAuthenticatorKeyAsync(user);
        var key = await users.GetAuthenticatorKeyAsync(user);
        key.ShouldNotBeNullOrWhiteSpace();
        key!.Length.ShouldBe(32); // base32 secret, readable through the store

        var db = scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>();
        var stored = await db.UserTokens.AsNoTracking().Where(t => t.UserId == user.Id && t.Name == "AuthenticatorKey").Select(t => t.Value).SingleAsync();
        stored.ShouldNotBe(key);
        stored!.ShouldNotContain(key);
    }
}
