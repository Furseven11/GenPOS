using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>What the portal leaves out for an account on the free trial (docs/SPRINT-11.md §4).</summary>
[Collection(PortalCollection.Name)]
public sealed class PortalPlanTests(PortalFactory factory)
{
    [Fact]
    public async Task Trial_account_sees_its_plan_but_not_the_central_management_pages()
    {
        var (_, email) = await TrialAsync();
        var client = await SignedInAsync(email);

        var home = await client.GetStringAsync("/");
        home.ShouldNotContain("href=\"products\"");
        home.ShouldNotContain("href=\"staff\"");
        home.ShouldContain("href=\"devices\"");
        foreach (var path in new[] { "/products", "/staff", "/staff/new", "/changes" })
        {
            var page = await client.GetStringAsync(path);
            page.ShouldContain("not in your plan", Case.Insensitive, path);
            page.ShouldNotContain("name=\"username\"");
        }

        (await client.GetStringAsync("/devices")).ShouldContain("Free trial");
    }

    [Fact]
    public async Task Trial_account_cannot_change_products_or_staff_and_cannot_add_a_second_device()
    {
        var (tenant, _) = await TrialAsync();
        var branch = await AddDeviceAsync(tenant);
        await using var scope = factory.Scope(tenant);
        var actor = new PortalActor(Guid.NewGuid(), tenant);
        var people = scope.ServiceProvider.GetRequiredService<PortalPeopleHandler>();
        var products = scope.ServiceProvider.GetRequiredService<PortalCatalogHandler>();
        var devices = scope.ServiceProvider.GetRequiredService<PortalDevicesHandler>();

        (await Should.ThrowAsync<PortalCatalogException>(() => people.AddUserAsync(actor, new PortalNewUser("ana", "Ana", [branch], null,
            new Dictionary<Guid, Guid>())))).Message.ShouldContain("Free trial");
        await Should.ThrowAsync<PortalCatalogException>(() => products.SaveAsync(actor, new PortalProductSave(Guid.NewGuid(), 1, "x", null, null, true,
            new Dictionary<string, decimal?>())));
        (await Should.ThrowAsync<CloudRequestException>(() => devices.CreateJoinCodeAsync(actor, branch, 24, null))).Message.ShouldContain("1 counter");
    }

    [Fact]
    public async Task A_feature_the_provider_paused_is_off_on_the_portal_and_says_so()
    {
        var (_, email) = await TrialAsync("UNLIMITED");
        var client = await SignedInAsync(email);
        await using var db = factory.OpenAll();
        db.StoppedFeatures.Add(new CloudStoppedFeatureRecord { Module = "central", StoppedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        try
        {
            var page = await client.GetStringAsync("/products");
            page.ShouldContain("Paused by your provider");
            page.ShouldNotContain("Not in your plan");
        }
        finally
        {
            db.StoppedFeatures.RemoveRange(db.StoppedFeatures);
            await db.SaveChangesAsync();
        }

        (await client.GetStringAsync("/products")).ShouldNotContain("Paused by your provider");
    }

    [Fact]
    public async Task A_page_that_fails_is_counted_for_the_provider_without_its_message()
    {
        var (tenant, email) = await TrialAsync("UNLIMITED");
        await using var broken = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddScoped<UniversalPOS.Application.Abstractions.Portal.IPortalReportQueries>(_ => throw new TimeoutException("Juan dela Cruz"))));
        var client = await SignedInAsync(email, broken);
        for (var i = 0; i < 2; i++)
        {
            (await client.GetAsync("/")).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        }

        await using var db = factory.OpenAll();
        var row = db.ServerErrors.Where(e => e.TenantId == tenant).ToList().ShouldHaveSingleItem();
        (row.Source, row.Kind, row.Count).ShouldBe(("portal", "TimeoutException", 2));
        row.Place.ShouldNotContain("Juan");
    }

    [Fact]
    public async Task Unlimited_account_keeps_the_central_management_pages()
    {
        var (_, email) = await TrialAsync("UNLIMITED");
        var client = await SignedInAsync(email);
        (await client.GetStringAsync("/")).ShouldContain("href=\"products\"");
        (await client.GetStringAsync("/products")).ShouldNotContain("not in your plan", Case.Insensitive);
    }

    [Fact]
    public async Task Owner_switches_a_module_off_for_one_store_and_a_module_not_bought_is_not_shown()
    {
        var (tenant, email) = await TrialAsync();
        var branch = await AddDeviceAsync(tenant);
        await using (var db = factory.OpenAll())
        {
            var account = db.Accounts.Single(a => a.TenantId == tenant);
            db.AccountModules.Add(new CloudAccountModuleRecord { AccountId = account.Id, Module = "fastfood", Included = true, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var client = await SignedInAsync(email);
        var page = await client.GetStringAsync("/modules");
        page.ShouldContain("Main store");
        page.ShouldContain("Fast food and caf");
        page.ShouldContain("Want to add another service?");
        foreach (var missing in new[] { "food", "gadgets", "eservices", "recipes" })
        {
            page.ShouldNotContain($"value=\"{missing}\"");
        }

        await using var scope = factory.Scope(tenant);
        var handler = scope.ServiceProvider.GetRequiredService<PortalModulesHandler>();
        var actor = new PortalActor(Guid.NewGuid(), tenant);
        await handler.SaveAsync(actor, branch, new HashSet<string> { "store", "food" }); // food is not bought: ignored
        (await handler.GetAsync(actor)).Stores.Single().Off.ShouldBe(["fastfood"]);
        await Should.ThrowAsync<PortalCatalogException>(() => handler.SaveAsync(actor, branch, new HashSet<string> { "food" }));
        await Should.ThrowAsync<PortalNotFoundException>(() => handler.SaveAsync(actor, Guid.NewGuid(), new HashSet<string> { "store" }));
        await handler.SaveAsync(actor, branch, new HashSet<string> { "store", "fastfood" });
        (await handler.GetAsync(actor)).Stores.Single().Off.ShouldBeEmpty();
    }

    [Fact]
    public async Task Reports_list_only_services_the_business_has_or_once_used()
    {
        var (tenant, email) = await TrialAsync();
        var branch = await AddDeviceAsync(tenant);
        var client = await SignedInAsync(email);
        string[] others = ["food", "fastfood", "gadgets", "ewallet"];
        foreach (var path in new[] { "/reports", "/reports?tab=store", "/" }) // the report menu and the quick search
        {
            var page = await client.GetStringAsync(path);
            page.ShouldContain("reports?tab=store");
            foreach (var tab in others)
            {
                page.ShouldNotContain("tab=" + tab);
            }
        }

        // A voided test sale does not bring a service back; a real one does, in the reports only.
        await using var db = factory.OpenAll();
        var device = db.Devices.First(d => d.TenantId == tenant).Id;
        CloudSaleRecord Sale(string type, string? code, DateTimeOffset? voided) => new()
        {
            Id = Guid.CreateVersion7(), TenantId = tenant, BranchId = branch, DeviceId = device, Number = Guid.NewGuid().ToString("N")[..12],
            OccurredAt = DateTimeOffset.UtcNow.AddYears(-1), Total = 100, LineCount = 1, InboxEventId = Guid.CreateVersion7(), OrderType = type, OrderCode = code, VoidedAt = voided,
        };
        db.Sales.Add(Sale("DineIn", null, null));
        db.Sales.Add(Sale("DineIn", "A1", DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var reports = await client.GetStringAsync("/reports");
        reports.ShouldContain("tab=food");
        reports.ShouldNotContain("tab=fastfood");
        (await client.GetStringAsync("/")).ShouldNotContain("tab=food");
    }

    [Fact]
    public async Task Reports_of_a_business_with_everything_list_every_service()
    {
        var (_, email) = await TrialAsync("UNLIMITED");
        var page = await (await SignedInAsync(email)).GetStringAsync("/reports");
        foreach (var tab in new[] { "store", "food", "fastfood", "gadgets", "ewallet" })
        {
            page.ShouldContain("tab=" + tab);
        }
    }

    [Fact]
    public async Task Saving_the_modules_form_works_in_the_browser()
    {
        var (tenant, email) = await TrialAsync("UNLIMITED");
        var branch = await AddDeviceAsync(tenant);
        var client = await SignedInAsync(email);
        var response = await PortalSetupTests.PostAsync(client, "/modules", await client.GetStringAsync("/modules"),
            new() { ["_handler"] = $"modules-{branch}", ["store"] = branch.ToString(), ["module"] = "food" });
        (await response.Content.ReadAsStringAsync()).ShouldContain("Saved for Main store");
    }

    private async Task<(Guid TenantId, string Email)> TrialAsync(string plan = "TRIAL")
    {
        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        await using var scope = factory.Scope();
        var tenant = scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>().Users.Single(u => u.Email == email).TenantId!.Value;
        await using var db = factory.OpenAll();
        var now = DateTimeOffset.UtcNow;
        db.Accounts.Add(new CloudAccountRecord
        {
            Id = Guid.CreateVersion7(), PlanCode = plan, TenantId = tenant, OwnerEmail = email, CreatedAt = now, StartedAt = now,
            EndsAt = plan == "TRIAL" ? now.AddDays(30) : null,
        });
        await db.SaveChangesAsync();
        return (tenant, email);
    }

    private async Task<Guid> AddDeviceAsync(Guid tenant)
    {
        await using var db = factory.OpenAll();
        var now = DateTimeOffset.UtcNow;
        var branch = new Branch(Guid.CreateVersion7(), tenant, "MAIN", "Main store", null, now);
        var device = new Device(Guid.CreateVersion7(), branch, "Counter 1", DevicePlatform.Android, "0.23.0", now);
        db.AddRange(branch, device, new DeviceCredential(Guid.CreateVersion7(), device.Id, tenant, branch.Id, "key", "ES256", now));
        await db.SaveChangesAsync();
        return branch.Id;
    }

    private async Task<HttpClient> SignedInAsync(string email, WebApplicationFactory<Program>? portal = null)
    {
        var client = (portal ?? factory).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await PortalSetupTests.PostAsync(client, "/login", await client.GetStringAsync("/login"),
            new() { ["Input.Email"] = email, ["Input.Password"] = "temporary password 1" });
        (await PortalSetupTests.PostAsync(client, "/login/code", await client.GetStringAsync("/login/code"),
            new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(factory, email) })).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return client;
    }
}
