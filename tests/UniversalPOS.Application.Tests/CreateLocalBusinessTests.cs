using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Application.Tests;

public sealed class CreateLocalBusinessTests : IDisposable
{
    private readonly TestApp _app = new();

    private FakeStore _store => _app.Store;

    private CreateLocalBusinessHandler Handler() => _app.Get<CreateLocalBusinessHandler>();

    internal static CreateLocalBusinessCommand ValidCommand() =>
        new("ACME", "Acme Trading Inc.", "Acme Mart", "MAIN", "Main Store", "Quezon City",
            "Counter 1", DevicePlatform.Android, "0.1.0", new FirstUserInput("owner", "Olivia Owner", "135790", "owner-password-1"));

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Creates_tenant_profile_branch_device_owner_settings_outbox_and_audit()
    {
        var result = await Handler().HandleAsync(ValidCommand());

        _store.Tenants.ShouldHaveSingleItem().Id.ShouldBe(result.TenantId);
        _store.Profiles.ShouldHaveSingleItem().TenantId.ShouldBe(result.TenantId);
        var branch = _store.Branches.ShouldHaveSingleItem();
        branch.TenantId.ShouldBe(result.TenantId);
        var device = _store.Devices.ShouldHaveSingleItem();
        device.BranchId.ShouldBe(branch.Id);
        device.TenantId.ShouldBe(result.TenantId);

        _store.Outbox.Select(o => o.EventType).Where(e => !e.StartsWith("catalog.", StringComparison.Ordinal)).ShouldBe(
        [
            SyncEventTypes.TenantCreated,
            SyncEventTypes.BusinessProfileCreated,
            SyncEventTypes.BranchCreated,
            SyncEventTypes.DeviceRegistered,
            SyncEventTypes.RoleCreated,
            SyncEventTypes.RoleCreated,
            SyncEventTypes.RoleCreated,
            SyncEventTypes.RoleCreated,
            SyncEventTypes.UserCreated,
        ]);

        // Catalog configuration seeded in the same transaction (Sprint 03): 8 units, 3 tax categories + rates, default price list.
        _store.Outbox.Count(o => o.EventType == Catalog.CatalogEvents.UnitUpserted).ShouldBe(Domain.Catalog.DefaultUnits.All.Count + Domain.Catalog.BuiltInCatalog.ExtraUnits.Count);
        _store.Outbox.Count(o => o.EventType == Catalog.CatalogEvents.TaxCategoryCreated).ShouldBe(3);
        _store.Outbox.Count(o => o.EventType == Catalog.CatalogEvents.TaxRateAdded).ShouldBe(3);
        _store.Outbox.Count(o => o.EventType == Catalog.CatalogEvents.PriceListCreated).ShouldBe(1);
        _store.Outbox.Count.ShouldBe(30 + Domain.Catalog.BuiltInCatalog.ExtraUnits.Count);
        _store.PriceLists.ShouldHaveSingleItem().IsDefault.ShouldBeTrue();
        _store.TaxSettingVersions.ShouldHaveSingleItem();
        _store.Audit.Select(a => a.Action).ShouldBe(["business.created_offline", "user.owner_created"]);
        _store.Settings.Count.ShouldBe(4); // 3 + the fixture's built-in lists key

        var owner = _store.Users.ShouldHaveSingleItem();
        owner.Id.ShouldBe(result.OwnerUserId);
        owner.Username.ShouldBe("owner");
        owner.PinHash.ShouldNotBe("135790");
        owner.PasswordHash.ShouldNotBeNull();
        _store.Roles.Select(r => r.Code).ShouldBe(["OWNER", "ADMIN", "MANAGER", "CASHIER"]);
        owner.RoleAssignments.ShouldHaveSingleItem().RoleId.ShouldBe(_store.Roles.Single(r => r.IsOwner).Id);
        _store.SecuritySettingVersions.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task All_ids_are_uuid_v7_and_timestamps_utc()
    {
        await Handler().HandleAsync(ValidCommand());
        _store.Tenants[0].Id.Version.ShouldBe(7);
        _store.Devices[0].Id.Version.ShouldBe(7);
        _store.Branches[0].CreatedAt.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public async Task Rejects_second_business_on_same_device()
    {
        await Handler().HandleAsync(ValidCommand());
        await Should.ThrowAsync<ValidationException>(() => Handler().HandleAsync(ValidCommand()));
        _store.Tenants.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Invalid_input_becomes_validation_error_and_writes_nothing()
    {
        var bad = ValidCommand() with { BranchCode = "" };
        await Should.ThrowAsync<ValidationException>(() => Handler().HandleAsync(bad));
        _store.Tenants.ShouldBeEmpty();
        _store.Outbox.ShouldBeEmpty();
    }

    [Fact]
    public async Task Failure_while_writing_outbox_writes_nothing()
    {
        _store.FailOnEnqueue = t => t == SyncEventTypes.DeviceRegistered ? new InvalidOperationException("boom") : null;

        await Should.ThrowAsync<InvalidOperationException>(() => Handler().HandleAsync(ValidCommand()));

        _store.Tenants.ShouldBeEmpty();
        _store.Branches.ShouldBeEmpty();
        _store.Outbox.ShouldBeEmpty();
        _store.Settings.Keys.ShouldBe([Catalog.CatalogSeeder.BuiltInListsVersionKey]); // only the test fixture's pre-set key
        _store.Users.ShouldBeEmpty();
        _store.Roles.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("12345", "owner-password-1")] // PIN too short
    [InlineData("111111", "owner-password-1")] // trivial PIN
    [InlineData("135790", "short")] // password too short
    public async Task Weak_owner_credentials_are_rejected_and_nothing_is_written(string pin, string password)
    {
        var cmd = ValidCommand() with { Owner = new FirstUserInput("owner", "Olivia", pin, password) };
        await Should.ThrowAsync<ValidationException>(() => Handler().HandleAsync(cmd));
        _store.Tenants.ShouldBeEmpty();
        _store.Users.ShouldBeEmpty();
    }

    [Fact]
    public async Task Outbox_payloads_never_contain_credential_hashes()
    {
        await Handler().HandleAsync(ValidCommand());
        var json = System.Text.Json.JsonSerializer.Serialize(_store.Outbox.Select(o => o.Payload).ToList());
        json.ShouldNotContain("fake$");
        json.ShouldNotContain("Hash", Case.Insensitive);
    }

    [Fact]
    public async Task Current_business_summary_reads_back_names_and_pending_count()
    {
        await Handler().HandleAsync(ValidCommand());
        var summary = await new GetCurrentBusinessHandler(_store, _store, _store, _store, _store, _store).HandleAsync();

        summary.ShouldNotBeNull();
        summary.BusinessName.ShouldBe("Acme Mart");
        summary.BranchName.ShouldBe("Main Store");
        summary.PendingOutboxCount.ShouldBe(30 + Domain.Catalog.BuiltInCatalog.ExtraUnits.Count);
    }

    [Fact]
    public async Task Current_business_is_null_before_first_run()
    {
        var summary = await new GetCurrentBusinessHandler(_store, _store, _store, _store, _store, _store).HandleAsync();
        summary.ShouldBeNull();
    }
}
