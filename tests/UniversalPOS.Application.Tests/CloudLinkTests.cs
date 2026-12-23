using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Application.Tests;

public sealed class CloudLinkTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    private async Task<CreateLocalBusinessResult> OwnerSignedInAsync()
    {
        var result = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", "135790");
        return result;
    }

    [Fact]
    public async Task Owner_links_the_offline_business_with_code_and_password()
    {
        var business = await OwnerSignedInAsync();
        var link = _app.Get<DeviceCloudLinkHandler>();

        await link.LinkBusinessAsync(new LinkBusinessCommand("abcd-efgh-jkmn", "owner-password-1"));

        var sent = _app.Cloud.Enrolments.ShouldHaveSingleItem();
        sent.Business!.TenantId.ShouldBe(business.TenantId);
        sent.Business.BranchId.ShouldBe(business.BranchId);
        sent.Device.DeviceId.ShouldBe(business.DeviceId);
        sent.PublicKey.ShouldBe("PUBKEY");
        sent.Signature.ShouldNotBeNullOrEmpty();
        _app.Cloud.Stored!.RefreshToken.ShouldBe("r0");
        _app.Store.Tenants.Single().IsLinkedToCloud.ShouldBeTrue();
        _app.Store.Audit.ShouldContain(a => a.Action == "business.linked_to_cloud");
        (await link.GetStatusAsync()).IsLinked.ShouldBeTrue();
    }

    [Fact]
    public async Task Linking_requires_the_owner_password_and_the_link_permission()
    {
        await OwnerSignedInAsync();
        var link = _app.Get<DeviceCloudLinkHandler>();
        await Should.ThrowAsync<ValidationException>(() => link.LinkBusinessAsync(new LinkBusinessCommand("abcd-efgh-jkmn", "wrong-password")));
        _app.Cloud.Enrolments.ShouldBeEmpty();

        var managerRole = _app.Store.Roles.Single(r => r.Code == "MANAGER").Id;
        await _app.Get<UserManagementHandler>().CreateAsync(new CreateUserCommand("mara", "Mara", "246801", "manager-pass-1",
            [_app.Store.Branches[0].Id], [new RoleAssignmentInput(managerRole, null)]));
        await _app.Get<SignInHandler>().SignInWithPinAsync("mara", "246801");
        await Should.ThrowAsync<ForbiddenException>(() => link.LinkBusinessAsync(new LinkBusinessCommand("abcd-efgh-jkmn", "manager-pass-1")));
    }

    [Fact]
    public async Task Malformed_code_is_rejected_before_calling_the_cloud()
    {
        await OwnerSignedInAsync();
        await Should.ThrowAsync<ValidationException>(() =>
            _app.Get<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand("123", "owner-password-1")));
        _app.Cloud.Enrolments.ShouldBeEmpty();
    }

    [Fact]
    public async Task Refused_enrolment_changes_nothing_locally()
    {
        await OwnerSignedInAsync();
        _app.Cloud.FailWith = new CloudRequestException(DeviceProblemTypes.CodeExpired, 400, "expired");
        await Should.ThrowAsync<CloudRequestException>(() =>
            _app.Get<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand("abcd-efgh-jkmn", "owner-password-1")));
        _app.Store.Tenants.Single().IsLinkedToCloud.ShouldBeFalse();
        _app.Cloud.Stored.ShouldBeNull();
    }

    [Fact]
    public async Task New_device_joins_an_account_and_gets_a_store_admin_only_when_the_cloud_has_no_owner()
    {
        var snapshot = new BusinessSnapshotDto(Guid.CreateVersion7(), "ACME", "Acme Mart", Guid.CreateVersion7(), "Acme Trading Inc.",
            "Acme Mart", "PHP", "Asia/Manila", Guid.CreateVersion7(), "MAIN", "Main Store", null, "Asia/Manila");
        _app.Cloud.JoinSnapshot = snapshot;

        await _app.Get<DeviceCloudLinkHandler>().JoinAccountAsync(new JoinAccountCommand("abcd-efgh-jkmn", "Counter 2", DevicePlatform.Android, "0.2.0"));

        _app.Store.Tenants.Single().Id.ShouldBe(snapshot.TenantId);
        _app.Store.Branches.Single().Id.ShouldBe(snapshot.BranchId);
        _app.Store.Devices.Single().Id.ShouldBe(_app.Cloud.Enrolments.Single().Device.DeviceId);
        // The business, store and device already exist in the cloud; the built-in lists are ready for the first download.
        _app.Store.Outbox.ShouldNotContain(o => o.AggregateId == snapshot.TenantId || o.AggregateId == snapshot.BranchId
                                                || o.AggregateId == _app.Store.Devices.Single().Id);
        _app.Store.Roles.Count(r => r.IsSystem).ShouldBe(4);
        _app.Store.Settings[AppSettingKeys.JoinedExistingAccount].ShouldBe("true");

        var firstUser = _app.Get<FirstUserHandler>();
        (await firstUser.GetStartupStateAsync()).ShouldBe(StartupState.NeedsFirstUser);
        (await _app.Get<JoinedOwnerHandler>().LoadAsync()).ShouldBeEmpty();
        await firstUser.CreateAsync(new FirstUserInput("admin2", "Counter Admin", "135790", "admin-password-1"));
        _app.Store.Roles.Single(r => r.Id == _app.Store.Users.Single().RoleAssignments.Single().RoleId).Code.ShouldBe("ADMIN");

        // A PIN and password reset from the portal must not let whoever holds the device set it up again.
        var admin = _app.Store.Users.Single();
        await _app.Get<SignInHandler>().SignInWithPinAsync("admin2", "135790");
        admin.ClearPin();
        admin.ClearPassword();
        (await firstUser.GetStartupStateAsync()).ShouldBe(StartupState.Ready);
    }

    [Fact]
    public async Task Token_provider_rotates_and_saves_the_refresh_token()
    {
        await OwnerSignedInAsync();
        await _app.Get<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand("abcd-efgh-jkmn", "owner-password-1"));
        var tokens = _app.Get<DeviceTokenProvider>();

        (await tokens.GetAccessTokenAsync()).ShouldBe("access-r0"); // remembered from enrolment
        (await tokens.GetAccessTokenAsync(forceRefresh: true)).ShouldBe("access-r1");
        _app.Cloud.Stored!.RefreshToken.ShouldBe("r1");
    }

    [Fact]
    public async Task Revocation_seen_on_refresh_is_recorded_and_makes_the_device_read_only_after_grace()
    {
        await OwnerSignedInAsync();
        await _app.Get<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand("abcd-efgh-jkmn", "owner-password-1"));
        _app.Cloud.FailWith = new CloudRequestException(DeviceProblemTypes.DeviceRevoked, 401, "revoked");

        await Should.ThrowAsync<CloudRequestException>(() => _app.Get<DeviceTokenProvider>().GetAccessTokenAsync(forceRefresh: true));

        var status = await _app.Get<DeviceCloudLinkHandler>().GetStatusAsync();
        status.RevokedAt.ShouldNotBeNull();
        status.IsReadOnly.ShouldBeFalse();
        _app.Store.Audit.ShouldContain(a => a.Action == "device.revoked_by_cloud");

        _app.Clock.Advance(TimeSpan.FromHours(25));
        (await _app.Get<DeviceCloudLinkHandler>().GetStatusAsync()).IsReadOnly.ShouldBeTrue();
        _app.Store.Tenants.ShouldHaveSingleItem(); // local data kept

        // Read-only must not stop the owner from putting the device back.
        var store = _app.Store.Branches.Single();
        _app.Cloud.FailWith = null;
        _app.Cloud.JoinSnapshot = _app.Cloud.Enrolments.Single().Business;
        await _app.Get<DeviceCloudLinkHandler>().ReconnectAsync(new ReconnectDeviceCommand("abcd-efgh-jkmn", "owner-password-1"));
        _app.Cloud.Enrolments[^1].Business.ShouldBeNull();
        _app.Cloud.Enrolments[^1].Device.ExpectedBranchId.ShouldBe(store.Id);
        var back = await _app.Get<DeviceCloudLinkHandler>().GetStatusAsync();
        back.RevokedAt.ShouldBeNull();
        back.IsReadOnly.ShouldBeFalse();
        back.NeedsReconnect.ShouldBeFalse();
    }
}
