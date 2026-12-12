using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Domain.Tests;

public class IdentityDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 1, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();

    private static User NewUser(string username = "Maria.Santos") => new(Guid.CreateVersion7(), Tenant, username, "Maria", Now);

    [Theory]
    [InlineData("ab")]
    [InlineData("has space")]
    [InlineData("dash-not-allowed")]
    [InlineData("")]
    public void Username_rules_are_enforced(string username) =>
        Should.Throw<DomainException>(() => NewUser(username));

    [Fact]
    public void Username_is_normalised_to_lower_case() => NewUser().Username.ShouldBe("maria.santos");

    [Fact]
    public void Failed_sign_ins_lock_at_the_limit_and_success_resets()
    {
        var u = NewUser();
        u.RecordFailedSignIn(3, Now).ShouldBe(SignInFailureOutcome.Counted);
        u.RecordFailedSignIn(3, Now).ShouldBe(SignInFailureOutcome.Counted);
        u.RecordFailedSignIn(3, Now).ShouldBe(SignInFailureOutcome.LockedNow);
        u.IsLocked.ShouldBeTrue();
        u.RecordFailedSignIn(3, Now).ShouldBe(SignInFailureOutcome.Counted); // already locked: no second lock event

        u.Unlock();
        u.IsLocked.ShouldBeFalse();
        u.FailedAttempts.ShouldBe(0);
    }

    [Fact]
    public void Disabled_user_cannot_record_a_successful_sign_in()
    {
        var u = NewUser();
        u.Disable(Now);
        Should.Throw<DomainException>(() => u.RecordSuccessfulSignIn(Now));
    }

    [Fact]
    public void User_needs_at_least_one_branch_and_role()
    {
        var u = NewUser();
        Should.Throw<DomainException>(() => u.SetBranches([], Now));
        u.SetBranches([Guid.CreateVersion7()], Now);
        Should.Throw<DomainException>(() => u.SetRoles([], Now));
    }

    [Fact]
    public void Branch_scoped_role_needs_access_to_that_branch_and_is_removed_with_it()
    {
        var u = NewUser();
        var b1 = Guid.CreateVersion7();
        var b2 = Guid.CreateVersion7();
        var role = Guid.CreateVersion7();
        u.SetBranches([b1], Now);
        Should.Throw<DomainException>(() => u.SetRoles([(role, b2)], Now));

        u.SetBranches([b1, b2], Now);
        u.SetRoles([(role, b2)], Now);
        u.RoleIdsAt(b2).ShouldBe([role]);
        u.RoleIdsAt(b1).ShouldBeEmpty();

        u.SetBranches([b1], Now);
        u.RoleAssignments.ShouldBeEmpty();
    }

    [Fact]
    public void All_branch_role_applies_everywhere()
    {
        var u = NewUser();
        var b1 = Guid.CreateVersion7();
        var role = Guid.CreateVersion7();
        u.SetBranches([b1], Now);
        u.SetRoles([(role, null)], Now);
        u.RoleIdsAt(b1).ShouldBe([role]);
    }

    [Fact]
    public void Owner_role_grants_everything_and_cannot_be_changed()
    {
        var owner = new Role(Guid.CreateVersion7(), Tenant, SystemRoles.Owner, "Owner", true, [], Now);
        Permissions.All.ShouldAllBe(p => owner.Grants(p.Key));
        Should.Throw<DomainException>(() => owner.SetPermissions([], Now));
        Should.Throw<DomainException>(() => owner.Disable(Now));
        Should.Throw<DomainException>(() => owner.Rename("Boss", Now));
    }

    [Fact]
    public void Custom_role_grants_only_its_permissions_and_rejects_unknown_keys()
    {
        var role = new Role(Guid.CreateVersion7(), Tenant, "SUPERVISOR", "Supervisor", false, [Permissions.AuditView], Now);
        role.Grants(Permissions.AuditView).ShouldBeTrue();
        role.Grants(Permissions.UsersManage).ShouldBeFalse();
        Should.Throw<DomainException>(() => role.SetPermissions(["sales.teleport"], Now));

        role.Disable(Now);
        role.Grants(Permissions.AuditView).ShouldBeFalse();
    }

    [Theory]
    [InlineData(2, 5, 6)]
    [InlineData(5, 0, 6)]
    [InlineData(5, 5, 5)] // never below 6 digits
    [InlineData(5, 31, 6)]
    public void Security_settings_ranges_are_enforced(int attempts, int autoLock, int minPin) =>
        Should.Throw<DomainException>(() => new SecuritySettings(attempts, autoLock, minPin));

    [Theory]
    [InlineData("12345")]
    [InlineData("12a456")]
    [InlineData("000000")]
    [InlineData("123456")]
    [InlineData("654321")]
    [InlineData("1234567890123")]
    public void Weak_or_malformed_pins_are_rejected(string pin) =>
        Should.Throw<DomainException>(() => SecuritySettings.Default.ValidatePin(pin));

    [Fact]
    public void Longer_minimum_pin_length_is_respected()
    {
        var settings = new SecuritySettings(minPinLength: 8);
        Should.Throw<DomainException>(() => settings.ValidatePin("135790"));
        settings.ValidatePin("13579024");
    }

    [Fact]
    public void Passwords_need_ten_characters() =>
        Should.Throw<DomainException>(() => SecuritySettings.ValidatePassword("too-short"));

    [Fact]
    public void Default_system_roles_cover_owner_admin_manager_cashier()
    {
        SystemRoles.Defaults.Select(d => d.Code).ShouldBe([SystemRoles.Owner, SystemRoles.Admin, SystemRoles.Manager, SystemRoles.Cashier]);
        SystemRoles.Defaults.Single(d => d.Code == SystemRoles.Admin).Permissions.ShouldNotContain(Permissions.BusinessLink);
    }
}
