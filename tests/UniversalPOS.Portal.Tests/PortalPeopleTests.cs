using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>Sprint 10 Step 3b: cashiers, roles and lost edits on the portal.</summary>
[Collection(PortalCollection.Name)]
public sealed class PortalPeopleTests(PortalFactory factory)
{
    private sealed record Shop(Guid TenantId, Guid Main, Guid Second, Guid Owner, Guid Cashier, Guid OwnerRole, Guid CashierRole, Guid ManagerRole);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private async Task<Shop> SeedAsync(Guid? tenantId = null)
    {
        await using var db = factory.OpenAll();
        var now = DateTimeOffset.UtcNow;
        Guid t;
        Guid main;
        if (tenantId is { } existing)
        {
            t = existing;
            var mainStore = new Branch(Guid.CreateVersion7(), t, "MAIN", "Main store", null, now);
            db.Add(mainStore);
            main = mainStore.Id;
        }
        else
        {
            var code = "U" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            var tenant = new Tenant(Guid.CreateVersion7(), code, "Shop " + code, now);
            var mainStore = new Branch(Guid.CreateVersion7(), tenant.Id, "MAIN", "Main store", null, now);
            db.AddRange(tenant, mainStore);
            t = tenant.Id;
            main = mainStore.Id;
        }

        var second = new Branch(Guid.CreateVersion7(), t, "S" + Guid.NewGuid().ToString("N")[..4].ToUpperInvariant(), "Second store", null, now);
        db.Add(second);
        Guid ownerRole = Guid.CreateVersion7(), cashierRole = Guid.CreateVersion7(), managerRole = Guid.CreateVersion7();
        Guid owner = Guid.CreateVersion7(), cashier = Guid.CreateVersion7();
        db.MasterRecords.AddRange(
            Master(t, "role", ownerRole, 1, new { id = ownerRole, tenantId = t, code = "OWNER", name = "Owner", isSystem = true, status = "Active", permissions = new[] { "users.manage" } }),
            Master(t, "role", cashierRole, 1, new { id = cashierRole, tenantId = t, code = "CASHIER", name = "Cashier", isSystem = true, status = "Active", permissions = new[] { "sales.sell", "some.future_key" } }),
            Master(t, "role", managerRole, 1, new { id = managerRole, tenantId = t, code = "MANAGER", name = "Manager", isSystem = true, status = "Active", permissions = new[] { "sales.sell" } }),
            Master(t, "user", owner, 2, new { id = owner, tenantId = t, username = "owner", displayName = "Olivia", status = "Active", branches = new[] { main },
                roles = new[] { new { roleId = ownerRole, branchId = (Guid?)null } }, rowVersion = 2 }),
            Master(t, "user", cashier, 1, new { id = cashier, tenantId = t, username = "maria", displayName = "Maria", status = "Active", branches = new[] { main },
                roles = new[] { new { roleId = cashierRole, branchId = (Guid?)null } }, rowVersion = 1 }));
        await db.SaveChangesAsync();
        return new Shop(t, main, second.Id, owner, cashier, ownerRole, cashierRole, managerRole);
    }

    private static CloudMasterRecord Master(Guid tenant, string kind, Guid id, long version, object payload) => new()
    {
        TenantId = tenant, Kind = kind, Id = id, RowVersion = version, Payload = JsonSerializer.Serialize(payload, Web), UpdatedAt = DateTimeOffset.UtcNow,
        Origin = "device",
    };

    [Fact]
    public async Task Owner_changes_store_access_roles_and_resets_a_PIN_and_the_last_owner_is_protected()
    {
        var shop = await SeedAsync();
        var other = await SeedAsync();
        await using var scope = factory.Scope(shop.TenantId);
        var handler = scope.ServiceProvider.GetRequiredService<PortalPeopleHandler>();
        var actor = new PortalActor(Guid.NewGuid(), shop.TenantId);
        var db = scope.ServiceProvider.GetRequiredService<CloudDbContext>();

        var users = await handler.UsersAsync(actor);
        users.Select(u => u.Username).ShouldBe(["maria", "owner"]);
        users.Single(u => u.Username == "maria").Roles.ShouldBe("Cashier");

        // Maria also works at the second store, as a manager there, and her PIN is reset.
        await handler.SaveUserAsync(actor, new PortalUserSave(shop.Cashier, 1, "Maria Santos", true, [shop.Main, shop.Second], shop.CashierRole,
            new Dictionary<Guid, Guid> { [shop.Second] = shop.ManagerRole }, ResetPin: true));
        var row = await db.MasterRecords.AsNoTracking().SingleAsync(m => m.TenantId == shop.TenantId && m.Kind == "user" && m.Id == shop.Cashier);
        row.RowVersion.ShouldBe(2);
        row.Origin.ShouldBe("portal");
        using (var doc = JsonDocument.Parse(row.Payload))
        {
            var p = doc.RootElement;
            p.GetProperty("displayName").GetString().ShouldBe("Maria Santos");
            p.GetProperty("branches").GetArrayLength().ShouldBe(2);
            p.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("roleId").GetGuid()).ShouldBe([shop.CashierRole, shop.ManagerRole], ignoreOrder: true);
            p.TryGetProperty("pinResetId", out _).ShouldBeTrue();
            p.TryGetProperty("pinHash", out _).ShouldBeFalse();
        }

        var audit = scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>();
        (await audit.Audit.AnyAsync(a => a.TenantId == shop.TenantId && a.Action == "user.pin_reset")).ShouldBeTrue();

        // The only owner can't be disabled or lose the Owner role; an old form is refused.
        await Should.ThrowAsync<PortalCatalogException>(() => handler.SaveUserAsync(actor, new PortalUserSave(shop.Owner, 2, "Olivia", false, [shop.Main],
            shop.OwnerRole, new Dictionary<Guid, Guid>(), false)));
        await Should.ThrowAsync<PortalCatalogException>(() => handler.SaveUserAsync(actor, new PortalUserSave(shop.Owner, 2, "Olivia", true, [shop.Main],
            shop.CashierRole, new Dictionary<Guid, Guid>(), false)));
        await Should.ThrowAsync<PortalCatalogException>(() => handler.SaveUserAsync(actor, new PortalUserSave(shop.Cashier, 1, "Stale", true, [shop.Main],
            shop.CashierRole, new Dictionary<Guid, Guid>(), false)));

        // Another business's user, store or role can't be used.
        await Should.ThrowAsync<PortalNotFoundException>(() => handler.GetUserAsync(actor, other.Cashier));
        await Should.ThrowAsync<PortalCatalogException>(() => handler.SaveUserAsync(actor, new PortalUserSave(shop.Cashier, 2, "Maria", true, [other.Main],
            shop.CashierRole, new Dictionary<Guid, Guid>(), false)));
        await Should.ThrowAsync<PortalCatalogException>(() => handler.SaveUserAsync(actor, new PortalUserSave(shop.Cashier, 2, "Maria", true, [shop.Main],
            other.CashierRole, new Dictionary<Guid, Guid>(), false)));

        // Role permissions: the Owner role can't change; an unknown key from a newer app is kept.
        await Should.ThrowAsync<PortalCatalogException>(() => handler.SaveRoleAsync(actor, new PortalRoleSave(shop.OwnerRole, 1, [])));
        var cashierRole = await handler.GetRoleAsync(actor, shop.CashierRole);
        cashierRole.Permissions.Single(p => p.Key == "sales.sell").Granted.ShouldBeTrue();
        await handler.SaveRoleAsync(actor, new PortalRoleSave(shop.CashierRole, 1, ["sales.sell", "customers.view"]));
        var role = await db.MasterRecords.AsNoTracking().SingleAsync(m => m.TenantId == shop.TenantId && m.Kind == "role" && m.Id == shop.CashierRole);
        role.RowVersion.ShouldBe(2);
        role.Payload.ShouldContain("customers.view");
        role.Payload.ShouldContain("some.future_key");
        await Should.ThrowAsync<PortalNotFoundException>(() => handler.GetRoleAsync(actor, other.CashierRole));

        // Lost edits are listed per business.
        await using var all = factory.OpenAll(); // devices' uploads write these, never the portal
        all.MasterConflicts.Add(new CloudMasterConflictRecord { Id = Guid.CreateVersion7(), TenantId = shop.TenantId, Kind = "user", RecordId = shop.Cashier,
            DeviceId = Guid.NewGuid(), DeviceVersion = 2, ServerVersion = 3, DevicePayload = "{}", At = DateTimeOffset.UtcNow });
        await all.SaveChangesAsync();
        var lost = await handler.ConflictsAsync(actor);
        lost.Single().Record.ShouldBe("Maria Santos");
        (await handler.ConflictsAsync(new PortalActor(Guid.NewGuid(), other.TenantId))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Owner_adds_a_cashier_and_resets_a_password_but_not_the_only_owners()
    {
        var shop = await SeedAsync();
        var other = await SeedAsync();
        await using var scope = factory.Scope(shop.TenantId);
        var handler = scope.ServiceProvider.GetRequiredService<PortalPeopleHandler>();
        var actor = new PortalActor(Guid.NewGuid(), shop.TenantId);
        var db = scope.ServiceProvider.GetRequiredService<CloudDbContext>();

        var form = await handler.NewUserFormAsync(actor);
        form.Stores.Count.ShouldBe(2);
        var id = await handler.AddUserAsync(actor, new PortalNewUser("  Juan ", "Juan Cruz", [shop.Second], shop.CashierRole, new Dictionary<Guid, Guid>()));
        var row = await db.MasterRecords.AsNoTracking().SingleAsync(m => m.TenantId == shop.TenantId && m.Kind == "user" && m.Id == id);
        row.RowVersion.ShouldBe(1);
        row.Origin.ShouldBe("portal");
        using (var doc = JsonDocument.Parse(row.Payload))
        {
            doc.RootElement.GetProperty("username").GetString().ShouldBe("juan");
            doc.RootElement.GetProperty("branches").EnumerateArray().Single().GetGuid().ShouldBe(shop.Second);
        }

        (await handler.UsersAsync(actor)).Select(u => u.Username).ShouldContain("juan");
        await Should.ThrowAsync<PortalCatalogException>(() => handler.AddUserAsync(actor,
            new PortalNewUser("MARIA", "Another Maria", [shop.Main], shop.CashierRole, new Dictionary<Guid, Guid>())));
        await Should.ThrowAsync<PortalCatalogException>(() => handler.AddUserAsync(actor,
            new PortalNewUser("pedro", "Pedro", [other.Main], shop.CashierRole, new Dictionary<Guid, Guid>())));
        await Should.ThrowAsync<PortalCatalogException>(() => handler.AddUserAsync(actor,
            new PortalNewUser("pedro", "Pedro", [shop.Main], null, new Dictionary<Guid, Guid>())));

        // Password reset: fine for the cashier, refused for the only owner.
        await handler.SaveUserAsync(actor, new PortalUserSave(shop.Cashier, 1, "Maria", true, [shop.Main], shop.CashierRole,
            new Dictionary<Guid, Guid>(), false, ResetPassword: true));
        (await db.MasterRecords.AsNoTracking().SingleAsync(m => m.TenantId == shop.TenantId && m.Kind == "user" && m.Id == shop.Cashier))
            .Payload.ShouldContain("passwordResetId");
        await Should.ThrowAsync<PortalCatalogException>(() => handler.SaveUserAsync(actor, new PortalUserSave(shop.Owner, 2, "Olivia", true, [shop.Main],
            shop.OwnerRole, new Dictionary<Guid, Guid>(), false, ResetPassword: true)));
        var audit = scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>();
        (await audit.Audit.AnyAsync(a => a.TenantId == shop.TenantId && a.Action == "user.added")).ShouldBeTrue();
        (await audit.Audit.AnyAsync(a => a.TenantId == shop.TenantId && a.Action == "user.password_reset")).ShouldBeTrue();
    }

    [Fact]
    public async Task Staff_pages_need_sign_in_and_render_for_the_owner()
    {
        var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (await anonymous.GetAsync("/staff")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await anonymous.GetAsync("/changes")).StatusCode.ShouldBe(HttpStatusCode.Redirect);

        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await client.GetStringAsync("/login");
        await PortalSetupTests.PostAsync(client, "/login", login, new() { ["Input.Email"] = email, ["Input.Password"] = "temporary password 1" });
        var codePage = await client.GetStringAsync("/login/code");
        await PortalSetupTests.PostAsync(client, "/login/code", codePage, new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(factory, email) });

        Guid tenantId;
        await using (var scope = factory.Scope())
        {
            tenantId = await scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>().Users.Where(u => u.Email == email)
                .Select(u => u.TenantId!.Value).SingleAsync();
        }

        var shop = await SeedAsync(tenantId);
        (await client.GetStringAsync("/staff")).ShouldContain("Maria");
        var edit = await client.GetStringAsync($"/staff/{shop.Cashier}");
        edit.ShouldContain("Second store");
        edit.ShouldContain("Reset the PIN");
        edit.ShouldContain("Reset the password");
        (await client.GetStringAsync("/staff/new")).ShouldContain("Add a person");
        (await client.GetStringAsync($"/staff/roles/{shop.CashierRole}")).ShouldContain("sales.sell");
        (await client.GetStringAsync($"/staff/roles/{shop.OwnerRole}")).ShouldContain("Role not found");
        (await client.GetStringAsync("/changes")).ShouldContain("No lost edits");
    }
}
