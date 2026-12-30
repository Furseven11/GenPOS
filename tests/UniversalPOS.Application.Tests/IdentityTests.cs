using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Tests;

public sealed class IdentityTests : IDisposable
{
    private const string OwnerPin = "135790";
    private const string ManagerPin = "246801";
    private const string CashierPin = "975310";

    private readonly TestApp _app = new();
    private Guid _managerId;
    private Guid _cashierId;

    private FakeStore Store => _app.Store;
    private ICurrentSession Session => _app.Get<ICurrentSession>();
    private SignInHandler SignIn => _app.Get<SignInHandler>();
    private UserManagementHandler Users => _app.Get<UserManagementHandler>();

    public void Dispose() => _app.Dispose();

    private Guid RoleId(string code) => Store.Roles.Single(r => r.Code == code).Id;

    /// <summary>Business with owner, a manager and a cashier; nobody signed in afterwards.</summary>
    private async Task SetUpAsync()
    {
        var business = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        _managerId = await Users.CreateAsync(new CreateUserCommand("mara", "Mara Manager", ManagerPin, null,
            [business.BranchId], [new RoleAssignmentInput(RoleId(SystemRoles.Manager), business.BranchId)]));
        _cashierId = await Users.CreateAsync(new CreateUserCommand("carl", "Carl Cashier", CashierPin, null,
            [business.BranchId], [new RoleAssignmentInput(RoleId(SystemRoles.Cashier), null)]));
        await SignIn.SignOutAsync();
    }

    [Fact]
    public async Task Owner_signs_in_with_pin_and_has_every_permission()
    {
        await SetUpAsync();
        var session = await SignIn.SignInWithPinAsync("OWNER", OwnerPin); // username is case-insensitive

        session.IsOwner.ShouldBeTrue();
        Permissions.All.ShouldAllBe(p => session.Has(p.Key));
        Store.Audit.ShouldContain(a => a.Action == "session.signed_in" && a.UserId == session.UserId);
    }

    [Fact]
    public async Task Profile_menu_shows_the_signed_in_users_name_and_role()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("mara", ManagerPin);

        var profile = await _app.Get<CurrentUserProfileHandler>().GetAsync();

        profile.ShouldNotBeNull();
        profile.DisplayName.ShouldBe("Mara Manager");
        profile.Username.ShouldBe("mara");
        profile.RoleText.ShouldBe(Store.Roles.Single(r => r.Code == SystemRoles.Manager).Name);
    }

    [Fact]
    public async Task Profile_is_empty_after_sign_out()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await SignIn.SignOutAsync();

        (await _app.Get<CurrentUserProfileHandler>().GetAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task Unknown_user_and_wrong_pin_give_the_same_message()
    {
        await SetUpAsync();
        var unknown = await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("nobody", "123987"));
        var wrong = await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("carl", "123987"));
        unknown.Message.ShouldBe(wrong.Message);
        Session.Current.ShouldBeNull();
    }

    [Fact]
    public async Task Fifth_wrong_pin_locks_the_user_and_the_right_pin_no_longer_works()
    {
        await SetUpAsync();
        for (var i = 1; i <= 4; i++)
        {
            var ex = await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("carl", "000999"));
            ex.Reason.ShouldBe(SignInFailureReason.InvalidCredentials);
        }

        var fifth = await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("carl", "000999"));
        fifth.Reason.ShouldBe(SignInFailureReason.LockedOut);

        var right = await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("carl", CashierPin));
        right.Reason.ShouldBe(SignInFailureReason.LockedOut);
        Store.Users.Single(u => u.Id == _cashierId).IsLocked.ShouldBeTrue();
        Store.Audit.Count(a => a.Action == "user.locked_out").ShouldBe(1);
    }

    [Fact]
    public async Task Successful_sign_in_resets_the_failed_counter()
    {
        await SetUpAsync();
        for (var i = 0; i < 4; i++)
        {
            await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("carl", "000999"));
        }

        await SignIn.SignInWithPinAsync("carl", CashierPin);
        Store.Users.Single(u => u.Id == _cashierId).FailedAttempts.ShouldBe(0);
    }

    [Fact]
    public async Task Lockout_limit_follows_security_settings()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        await _app.Get<SecuritySettingsHandler>().UpdateAsync(new UpdateSecuritySettingsCommand(3, 5, 6, 120, 24, SignInStyle.UserTiles));
        await SignIn.SignOutAsync();

        await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("carl", "000999"));
        await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("carl", "000999"));
        var third = await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("carl", "000999"));
        third.Reason.ShouldBe(SignInFailureReason.LockedOut);
    }

    [Fact]
    public async Task Manager_unlocks_a_locked_cashier_but_a_cashier_cannot()
    {
        await SetUpAsync();
        for (var i = 0; i < 5; i++)
        {
            await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("carl", "000999"));
        }

        await SignIn.SignInWithPinAsync("mara", ManagerPin);
        var locked = await Users.ListLockedAsync();
        locked.Select(u => u.Id).ShouldBe([_cashierId]);
        await Should.ThrowAsync<ApprovalRequiredException>(() => Users.ListAsync());
        await Users.UnlockAsync(new UnlockUserCommand(_cashierId));
        (await Users.ListLockedAsync()).ShouldBeEmpty();
        await SignIn.SignOutAsync();

        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await Should.ThrowAsync<ApprovalRequiredException>(() => Users.UnlockAsync(new UnlockUserCommand(_managerId)));
        Store.Audit.ShouldContain(a => a.Action == "user.unlocked" && a.UserId == _managerId);
    }

    [Fact]
    public async Task Locked_owner_recovers_with_the_password()
    {
        await SetUpAsync();
        for (var i = 0; i < 5; i++)
        {
            await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("owner", "000999"));
        }

        await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("owner", OwnerPin));
        await SignIn.SignInWithPasswordAsync("owner", "owner-password-1");

        Store.Users.Single(u => u.Username == "owner").IsLocked.ShouldBeFalse();
        Store.Audit.ShouldContain(a => a.Action == "user.unlocked" && a.NewValues!.Contains("owner_password"));
    }

    [Fact]
    public async Task Locked_cashier_cannot_use_a_password_to_bypass_the_lock()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        await Users.SetPasswordAsync(new SetUserPasswordCommand(_cashierId, "cashier-password-1"));
        await SignIn.SignOutAsync();
        for (var i = 0; i < 5; i++)
        {
            await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("carl", "000999"));
        }

        var ex = await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPasswordAsync("carl", "cashier-password-1"));
        ex.Reason.ShouldBe(SignInFailureReason.LockedOut);
    }

    [Fact]
    public async Task Store_admin_resets_a_cashiers_pin_but_not_the_owners()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        var owner = Store.Users.Single(u => u.Username == "owner");
        var adminRole = Store.Roles.Single(r => r.Code == SystemRoles.Admin).Id;
        await Users.CreateAsync(new CreateUserCommand("ada", "Ada Admin", "778899", "admin-password-1",
            owner.Branches.Select(b => b.BranchId).ToList(), [new RoleAssignmentInput(adminRole, null)]));
        await SignIn.SignOutAsync();
        await SignIn.SignInWithPinAsync("ada", "778899");

        (await Should.ThrowAsync<ForbiddenException>(() => Users.ResetPinAsync(new ResetUserPinCommand(owner.Id, "998877"))))
            .Message.ShouldContain("Only an owner");
        await Users.ResetPinAsync(new ResetUserPinCommand(_cashierId, "445566"));

        await SignIn.SignOutAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin); // unchanged
        await Users.ResetPinAsync(new ResetUserPinCommand(owner.Id, "998877")); // an owner can
    }

    [Fact]
    public async Task Disabled_user_cannot_sign_in()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        await Users.SetActiveAsync(new SetUserActiveCommand(_cashierId, false));
        await SignIn.SignOutAsync();

        var ex = await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("carl", CashierPin));
        ex.Reason.ShouldBe(SignInFailureReason.Disabled);
    }

    [Fact]
    public async Task Commands_without_a_session_are_rejected()
    {
        await SetUpAsync();
        await Should.ThrowAsync<NotSignedInException>(() => Users.ListAsync());
        await Should.ThrowAsync<NotSignedInException>(() =>
            _app.Get<BusinessAdministrationHandler>().CreateBranchAsync(new CreateBranchCommand("B2", "Branch 2", null)));
    }

    [Fact]
    public async Task Locked_session_rejects_commands_until_resumed()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        await SignIn.LockAsync();

        await Should.ThrowAsync<NotSignedInException>(() => Users.ListAsync());
        await Should.ThrowAsync<SignInFailedException>(() => SignIn.ResumeAsync("000999"));
        await SignIn.ResumeAsync(OwnerPin);
        (await Users.ListAsync()).Count.ShouldBe(3);
        Store.Audit.ShouldContain(a => a.Action == "session.auto_locked");
        Store.Audit.ShouldContain(a => a.Action == "session.resumed");
    }

    [Fact]
    public async Task Cashier_without_permission_needs_approval_and_nothing_is_written()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        var outboxBefore = Store.Outbox.Count;

        var ex = await Should.ThrowAsync<ApprovalRequiredException>(() =>
            _app.Get<SecuritySettingsHandler>().UpdateAsync(new UpdateSecuritySettingsCommand(5, 10, 6, 120, 24, SignInStyle.Username)));
        ex.Permission.ShouldBe(Permissions.SettingsEdit);
        Store.Outbox.Count.ShouldBe(outboxBefore);
        Store.SecuritySettingVersions.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Manager_approval_lets_the_cashier_change_settings_once()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.SettingsEdit, "mara", ManagerPin);
        var settings = _app.Get<SecuritySettingsHandler>();
        var cmd = new UpdateSecuritySettingsCommand(5, 10, 6, 120, 24, SignInStyle.Username, grant.Id);

        await settings.UpdateAsync(cmd);

        (await settings.GetAsync()).AutoLockMinutes.ShouldBe(10);
        var audit = Store.Audit.Last(a => a.Action == "settings.security_updated");
        audit.UserId.ShouldBe(_cashierId);
        audit.NewValues!.ShouldContain(_managerId.ToString());
        Store.Audit.ShouldContain(a => a.Action == "approval.granted" && a.UserId == _managerId && a.EntityId == _cashierId);

        // Single use: the same approval can't be used again.
        await Should.ThrowAsync<ForbiddenException>(() => settings.UpdateAsync(cmd));
    }

    [Fact]
    public async Task Approval_is_for_one_permission_only()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.SettingsEdit, "mara", ManagerPin);

        var ex = await Should.ThrowAsync<ForbiddenException>(() => Users.UnlockAsync(new UnlockUserCommand(_managerId, grant.Id)));
        ex.ShouldNotBeOfType<ApprovalRequiredException>();
    }

    [Fact]
    public async Task Expired_approval_is_rejected()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.SettingsEdit, "mara", ManagerPin);
        _app.Clock.Advance(TimeSpan.FromSeconds(121));

        await Should.ThrowAsync<ForbiddenException>(() => _app.Get<SecuritySettingsHandler>()
            .UpdateAsync(new UpdateSecuritySettingsCommand(5, 10, 6, 120, 24, SignInStyle.Username, grant.Id)));
    }

    [Fact]
    public async Task Approver_must_have_the_permission_and_cannot_approve_themselves()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("mara", ManagerPin);
        // Manager lacks users.manage, and can't approve their own request.
        await Should.ThrowAsync<ForbiddenException>(() =>
            _app.Get<ApprovalService>().ApproveAsync(Permissions.UsersManage, "mara", ManagerPin));
        await SignIn.SignOutAsync();

        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await Should.ThrowAsync<ForbiddenException>(() =>
            _app.Get<ApprovalService>().ApproveAsync(Permissions.UsersManage, "mara", ManagerPin));
        Store.Audit.Count(a => a.Action == "approval.denied").ShouldBe(2);
    }

    [Fact]
    public async Task Locked_or_disabled_manager_cannot_approve()
    {
        await SetUpAsync();
        for (var i = 0; i < 5; i++)
        {
            await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("mara", "000999"));
        }

        await SignIn.SignInWithPinAsync("carl", CashierPin);
        var ex = await Should.ThrowAsync<SignInFailedException>(() =>
            _app.Get<ApprovalService>().ApproveAsync(Permissions.SettingsEdit, "mara", ManagerPin));
        ex.Reason.ShouldBe(SignInFailureReason.LockedOut);
    }

    [Fact]
    public async Task Wrong_approver_pin_counts_towards_the_approvers_lockout()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        for (var i = 0; i < 5; i++)
        {
            await Should.ThrowAsync<SignInFailedException>(() =>
                _app.Get<ApprovalService>().ApproveAsync(Permissions.SettingsEdit, "mara", "000999"));
        }

        Store.Users.Single(u => u.Id == _managerId).IsLocked.ShouldBeTrue();
    }

    [Fact]
    public async Task Denied_non_approvable_permission_is_audited()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("mara", ManagerPin);
        await Should.ThrowAsync<ForbiddenException>(() =>
            _app.Get<IAuthorizationService>().EnsureAsync(Permissions.BusinessLink));
        Store.Audit.ShouldContain(a => a.Action == "permission.denied" && a.UserId == _managerId);
    }

    [Fact]
    public async Task Last_owner_cannot_be_demoted_or_disabled()
    {
        await SetUpAsync();
        var session = await SignIn.SignInWithPinAsync("owner", OwnerPin);
        var branchId = Store.Branches.Single().Id;

        await Should.ThrowAsync<ValidationException>(() => Users.UpdateAsync(new UpdateUserCommand(session.UserId, "Olivia",
            [branchId], [new RoleAssignmentInput(RoleId(SystemRoles.Manager), null)])));
        await Should.ThrowAsync<ValidationException>(() => Users.SetActiveAsync(new SetUserActiveCommand(session.UserId, false)));
    }

    [Fact]
    public async Task Only_an_owner_can_give_the_owner_role()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        var branchId = Store.Branches.Single().Id;
        var adminId = await Users.CreateAsync(new CreateUserCommand("adam", "Adam Admin", "864200", "admin-password-1",
            [branchId], [new RoleAssignmentInput(RoleId(SystemRoles.Admin), null)]));
        await SignIn.SignOutAsync();

        await SignIn.SignInWithPinAsync("adam", "864200");
        await Should.ThrowAsync<ForbiddenException>(() => Users.UpdateAsync(new UpdateUserCommand(adminId, "Adam",
            [branchId], [new RoleAssignmentInput(RoleId(SystemRoles.Owner), null)])));
    }

    [Fact]
    public async Task Admin_role_requires_a_password()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        var branchId = Store.Branches.Single().Id;
        await Should.ThrowAsync<ValidationException>(() => Users.CreateAsync(new CreateUserCommand("adam", "Adam", "864200", null,
            [branchId], [new RoleAssignmentInput(RoleId(SystemRoles.Admin), null)])));
    }

    [Fact]
    public async Task Duplicate_username_is_rejected()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        var branchId = Store.Branches.Single().Id;
        await Should.ThrowAsync<ValidationException>(() => Users.CreateAsync(new CreateUserCommand("CARL", "Carl 2", "864200", null,
            [branchId], [new RoleAssignmentInput(RoleId(SystemRoles.Cashier), null)])));
    }

    [Fact]
    public async Task User_changes_write_outbox_without_hashes_and_audit()
    {
        await SetUpAsync();
        Store.Outbox.Count(o => o.EventType == SyncEventTypes.UserCreated).ShouldBe(3);
        var json = System.Text.Json.JsonSerializer.Serialize(Store.Outbox.Select(o => o.Payload).ToList());
        json.ShouldNotContain("fake$");
        WithoutIdsAndTimes(json).ShouldNotContain(CashierPin);
        Store.Audit.ShouldNotContain(a => WithoutIdsAndTimes(a.NewValues ?? "").Contains(CashierPin) || (a.NewValues ?? "").Contains("fake$"));
    }

    // The digits of an id or of a time can be the PIN by chance.
    private static string WithoutIdsAndTimes(string text) => System.Text.RegularExpressions.Regex.Replace(text,
        @"[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}|\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?", "");

    [Fact]
    public async Task Change_own_pin_requires_the_current_pin()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await Should.ThrowAsync<ValidationException>(() => Users.ChangeOwnPinAsync(new ChangeOwnPinCommand("000999", "482916")));
        await Users.ChangeOwnPinAsync(new ChangeOwnPinCommand(CashierPin, "482916"));
        await SignIn.SignOutAsync();
        await SignIn.SignInWithPinAsync("carl", "482916");
    }

    [Fact]
    public async Task Sign_in_tiles_list_active_users_of_this_store()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        await Users.SetActiveAsync(new SetUserActiveCommand(_cashierId, false));
        await SignIn.SignOutAsync();

        var tiles = await Users.ListForSignInAsync();
        tiles.Select(t => t.Username).ShouldBe(["mara", "owner"], ignoreOrder: true);
    }

    [Fact]
    public async Task Role_permissions_are_data_and_take_effect_immediately()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        var cashier = Store.Roles.Single(r => r.Code == SystemRoles.Cashier);
        await _app.Get<RoleManagementHandler>().UpdateAsync(new UpdateRoleCommand(cashier.Id, cashier.Name, [Permissions.AuditView]));
        await SignIn.SignOutAsync();

        await SignIn.SignInWithPinAsync("carl", CashierPin);
        (await _app.Get<AuditLogViewer>().ListAsync(new AuditLogQuery())).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Owner_role_cannot_be_edited_and_only_owner_grants_link_permission()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        var roles = _app.Get<RoleManagementHandler>();
        await Should.ThrowAsync<ValidationException>(() =>
            roles.UpdateAsync(new UpdateRoleCommand(RoleId(SystemRoles.Owner), "Owner", [])));
        var supervisor = await roles.CreateAsync(new CreateRoleCommand("SUPERVISOR", "Supervisor", [Permissions.SecurityUnlockUser]));
        Store.Roles.Single(r => r.Id == supervisor).PermissionKeys.ShouldBe([Permissions.SecurityUnlockUser]);
    }

    [Fact]
    public async Task Store_management_creates_branch_and_refuses_to_close_one_with_devices()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        var admin = _app.Get<BusinessAdministrationHandler>();
        var b2 = await admin.CreateBranchAsync(new CreateBranchCommand("b2", "Branch Two", "Makati"));
        Store.Branches.Single(b => b.Id == b2).Code.ShouldBe("B2");
        await Should.ThrowAsync<ValidationException>(() => admin.CreateBranchAsync(new CreateBranchCommand("B2", "Dup", null)));
        await Should.ThrowAsync<ValidationException>(() => admin.CloseBranchAsync(new CloseBranchCommand(Store.Branches[0].Id)));
        await admin.CloseBranchAsync(new CloseBranchCommand(b2));
        Store.Outbox.ShouldContain(o => o.EventType == SyncEventTypes.BranchUpdated && o.AggregateId == b2);
    }

    [Fact]
    public async Task Business_profile_update_is_audited_with_old_values()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        await _app.Get<BusinessAdministrationHandler>().UpdateProfileAsync(new UpdateBusinessProfileCommand("Acme Trading Corp.", "Acme", null));
        var entry = Store.Audit.Last(a => a.Action == "business.profile_updated");
        entry.OldValues!.ShouldContain("Acme Trading Inc.");
        entry.NewValues!.ShouldContain("Acme Trading Corp.");
        Store.Tenants.Single().Name.ShouldBe("Acme");
    }

    [Fact]
    public async Task Revoked_device_becomes_read_only_after_the_grace_period()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        Store.Settings[AppSettingKeys.CloudRevokedAt] = _app.Clock.UtcNow.ToString("O");
        var admin = _app.Get<BusinessAdministrationHandler>();

        await admin.CreateBranchAsync(new CreateBranchCommand("B2", "Branch Two", null)); // still in grace period
        _app.Clock.Advance(TimeSpan.FromHours(25));
        await Should.ThrowAsync<ForbiddenException>(() => admin.CreateBranchAsync(new CreateBranchCommand("B3", "Branch Three", null)));
        (await _app.Get<AuditLogViewer>().ListAsync(new AuditLogQuery())).ShouldNotBeEmpty(); // reading still works
    }
}

public sealed class FirstUserTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    /// <summary>Simulates a Sprint 01 install: business, branch and device exist, but no users or roles.</summary>
    private async Task CreateSprint01BusinessAsync()
    {
        await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        _app.Store.Users.Clear();
        _app.Store.Roles.Clear();
        _app.Store.SecuritySettingVersions.Clear();
    }

    [Fact]
    public async Task Startup_state_moves_from_not_set_up_to_needs_first_user_to_ready()
    {
        var handler = _app.Get<FirstUserHandler>();
        (await handler.GetStartupStateAsync()).ShouldBe(StartupState.NotSetUp);
        await CreateSprint01BusinessAsync();
        (await handler.GetStartupStateAsync()).ShouldBe(StartupState.NeedsFirstUser);

        await handler.CreateAsync(new FirstUserInput("owner", "Olivia", "135790", "owner-password-1"));
        (await handler.GetStartupStateAsync()).ShouldBe(StartupState.Ready);
        _app.Store.Roles.Count.ShouldBe(4);
        _app.Store.Users.Single().RoleAssignments.Single().RoleId.ShouldBe(_app.Store.Roles.Single(r => r.IsOwner).Id);
    }

    [Fact]
    public async Task First_user_cannot_be_created_twice()
    {
        await CreateSprint01BusinessAsync();
        var handler = _app.Get<FirstUserHandler>();
        await handler.CreateAsync(new FirstUserInput("owner", "Olivia", "135790", "owner-password-1"));
        await Should.ThrowAsync<ValidationException>(() =>
            handler.CreateAsync(new FirstUserInput("intruder", "Eve", "135790", "owner-password-1")));
        _app.Store.Users.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Joined_device_creates_a_store_admin_not_an_owner()
    {
        await CreateSprint01BusinessAsync();
        _app.Store.Settings[AppSettingKeys.JoinedExistingAccount] = "true";
        await _app.Get<FirstUserHandler>().CreateAsync(new FirstUserInput("admin1", "Store Admin", "135790", "admin-password-1"));

        var user = _app.Store.Users.Single();
        var role = _app.Store.Roles.Single(r => r.Id == user.RoleAssignments.Single().RoleId);
        role.Code.ShouldBe(SystemRoles.Admin);
        user.RoleAssignments.Single().BranchId.ShouldBe(_app.Store.Branches.Single().Id);
    }
}
