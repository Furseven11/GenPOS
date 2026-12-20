using Microsoft.Extensions.Logging.Abstractions;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Application.Tests;

public class CreateLocalBusinessTests
{
    private readonly FakeStore _store = new();
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 12, 1, 0, 0, TimeSpan.Zero));

    private CreateLocalBusinessHandler Handler() =>
        new(_store, _store, _store, _store, _store, _store, _store, _store, new GuidV7Generator(), _clock,
            NullLogger<CreateLocalBusinessHandler>.Instance);

    private static CreateLocalBusinessCommand ValidCommand() =>
        new("ACME", "Acme Trading Inc.", "Acme Mart", "MAIN", "Main Store", "Quezon City",
            "Counter 1", DevicePlatform.Android, "0.1.0");

    [Fact]
    public async Task Creates_tenant_profile_branch_device_settings_outbox_and_audit()
    {
        var result = await Handler().HandleAsync(ValidCommand());

        _store.Tenants.ShouldHaveSingleItem().Id.ShouldBe(result.TenantId);
        _store.Profiles.ShouldHaveSingleItem().TenantId.ShouldBe(result.TenantId);
        var branch = _store.Branches.ShouldHaveSingleItem();
        branch.TenantId.ShouldBe(result.TenantId);
        var device = _store.Devices.ShouldHaveSingleItem();
        device.BranchId.ShouldBe(branch.Id);
        device.TenantId.ShouldBe(result.TenantId);

        _store.Outbox.Select(o => o.EventType).ShouldBe(
        [
            SyncEventTypes.TenantCreated,
            SyncEventTypes.BusinessProfileCreated,
            SyncEventTypes.BranchCreated,
            SyncEventTypes.DeviceRegistered,
        ]);
        _store.Audit.ShouldHaveSingleItem().Action.ShouldBe("business.created_offline");
        _store.Settings.Count.ShouldBe(3);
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
        _store.Settings.ShouldBeEmpty();
    }

    [Fact]
    public async Task Current_business_summary_reads_back_names_and_pending_count()
    {
        await Handler().HandleAsync(ValidCommand());
        var summary = await new GetCurrentBusinessHandler(_store, _store, _store, _store, _store).HandleAsync();

        summary.ShouldNotBeNull();
        summary.BusinessName.ShouldBe("Acme Mart");
        summary.BranchName.ShouldBe("Main Store");
        summary.PendingOutboxCount.ShouldBe(4);
    }

    [Fact]
    public async Task Current_business_is_null_before_first_run()
    {
        var summary = await new GetCurrentBusinessHandler(_store, _store, _store, _store, _store).HandleAsync();
        summary.ShouldBeNull();
    }
}
