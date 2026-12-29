using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Identity;

/// <param name="BranchId">null = the role applies in every store the user has access to.</param>
public sealed record RoleAssignmentInput(Guid RoleId, Guid? BranchId);

public sealed record UserSummary(
    Guid Id,
    string Username,
    string DisplayName,
    bool IsActive,
    bool IsLocked,
    bool HasPassword,
    DateTimeOffset? LastSignInAt,
    IReadOnlyList<Guid> BranchIds,
    IReadOnlyList<RoleAssignmentInput> Roles);

/// <param name="HasPin">False for someone whose account came from the cloud and who has no PIN on this device yet.</param>
public sealed record SignInUser(Guid Id, string Username, string DisplayName, bool IsLocked, bool HasPin = true);

public sealed record CreateUserCommand(
    string Username,
    string DisplayName,
    string Pin,
    string? Password,
    IReadOnlyList<Guid> BranchIds,
    IReadOnlyList<RoleAssignmentInput> Roles,
    Guid? ApprovalId = null);

public sealed record UpdateUserCommand(
    Guid UserId,
    string DisplayName,
    IReadOnlyList<Guid> BranchIds,
    IReadOnlyList<RoleAssignmentInput> Roles,
    Guid? ApprovalId = null);

public sealed record ResetUserPinCommand(Guid UserId, string NewPin, Guid? ApprovalId = null);

/// <param name="NewPassword">null removes the password (not allowed for Owner/Admin).</param>
public sealed record SetUserPasswordCommand(Guid UserId, string? NewPassword, Guid? ApprovalId = null);

public sealed record SetUserActiveCommand(Guid UserId, bool Active, Guid? ApprovalId = null);

public sealed record UnlockUserCommand(Guid UserId, Guid? ApprovalId = null);

public sealed record ChangeOwnPinCommand(string CurrentPin, string NewPin);

public sealed record ChangeOwnPasswordCommand(string CurrentPassword, string NewPassword);

/// <summary>User management. Every command checks its permission and writes outbox + audit in one transaction.</summary>
public sealed class UserManagementHandler(
    IAuthorizationService authorization,
    IUserRepository users,
    IRoleRepository roles,
    IBranchRepository branches,
    ICredentialHasher hasher,
    ISecuritySettingsRepository securitySettings,
    DeviceContextReader deviceContext,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public async Task<IReadOnlyList<UserSummary>> ListAsync(Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.UsersManage, approvalId, cancellationToken);
        var list = await users.ListAsync(actor.TenantId, cancellationToken);
        return list.OrderBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase).Select(ToSummary).ToList();
    }

    /// <summary>Locked users, for managers who may unlock but not manage users.</summary>
    public async Task<IReadOnlyList<UserSummary>> ListLockedAsync(Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SecurityUnlockUser, approvalId, cancellationToken);
        var list = await users.ListAsync(actor.TenantId, cancellationToken);
        return list.Where(u => u.IsLocked)
            .OrderBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(ToSummary)
            .ToList();
    }

    /// <summary>Active users who can sign in at this store, for the sign-in tiles. Needs no session.</summary>
    public async Task<IReadOnlyList<SignInUser>> ListForSignInAsync(CancellationToken cancellationToken = default)
    {
        var context = await deviceContext.GetAsync(cancellationToken);
        if (context is null)
        {
            return [];
        }

        var allRoles = await roles.ListAsync(context.TenantId, cancellationToken);
        var ownerRoleIds = allRoles.Where(r => r.IsOwner).Select(r => r.Id).ToHashSet();
        var list = await users.ListAsync(context.TenantId, cancellationToken);
        return list
            .Where(u => u.IsActive && (u.HasBranch(context.BranchId) || u.RoleAssignments.Any(a => ownerRoleIds.Contains(a.RoleId))))
            .OrderBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(u => new SignInUser(u.Id, u.Username, u.DisplayName, u.IsLocked, u.PinHash is not null))
            .ToList();
    }

    public async Task<Guid> CreateAsync(CreateUserCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.UsersManage, command.ApprovalId, cancellationToken);
        var settings = await securitySettings.GetAsync(actor.TenantId, cancellationToken);
        var tenantRoles = await roles.ListAsync(actor.TenantId, cancellationToken);
        var now = clock.UtcNow;

        User user;
        try
        {
            user = new User(ids.NewId(), actor.TenantId, command.Username, command.DisplayName, now, actor.UserId);
            if (await users.GetByUsernameAsync(actor.TenantId, user.Username, cancellationToken) is not null)
            {
                throw new ValidationException($"The username '{user.Username}' is already taken.");
            }

            await ApplyAccessAsync(user, actor, command.BranchIds, command.Roles, tenantRoles, now, cancellationToken);
            settings.ValidatePin(command.Pin);
            user.SetPinHash(hasher.Hash(command.Pin), now);
            if (!string.IsNullOrEmpty(command.Password))
            {
                SecuritySettings.ValidatePassword(command.Password);
                user.SetPasswordHash(hasher.Hash(command.Password), now);
            }

            RequirePasswordForAdmins(user, tenantRoles);
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            users.Add(user);
            await outbox.EnqueueAsync(SyncEventTypes.UserCreated, "user", user.Id, UserPayload(user), ct);
            await auditLog.AppendAsync(Audit(actor, "user.created", user,
                new { user.Username, user.DisplayName, branches = user.Branches.Select(b => b.BranchId), roles = RolesOf(user) }), ct);
        }, cancellationToken);

        return user.Id;
    }

    public async Task UpdateAsync(UpdateUserCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.UsersManage, command.ApprovalId, cancellationToken);
        var user = await GetUserAsync(actor, command.UserId, cancellationToken);
        var tenantRoles = await roles.ListAsync(actor.TenantId, cancellationToken);
        var before = new { user.DisplayName, branches = user.Branches.Select(b => b.BranchId).ToList(), roles = RolesOf(user) };
        var wasOwner = IsOwner(user, tenantRoles);
        var now = clock.UtcNow;

        // Check everything that depends on the new roles before changing the entity.
        var willBeOwner = command.Roles.Any(a => tenantRoles.Any(r => r.Id == a.RoleId && r.IsOwner));
        if (wasOwner && !willBeOwner)
        {
            await EnsureAnotherActiveOwnerAsync(actor.TenantId, user.Id, tenantRoles, cancellationToken);
        }

        if (user.PasswordHash is null && NeedsPassword(command.Roles.Select(a => a.RoleId), tenantRoles))
        {
            throw new ValidationException(PasswordRequiredMessage);
        }

        try
        {
            user.Rename(command.DisplayName, now);
            await ApplyAccessAsync(user, actor, command.BranchIds, command.Roles, tenantRoles, now, cancellationToken);
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await outbox.EnqueueAsync(SyncEventTypes.UserUpdated, "user", user.Id, UserPayload(user), ct);
            await auditLog.AppendAsync(Audit(actor, "user.updated", user,
                new { user.DisplayName, branches = user.Branches.Select(b => b.BranchId), roles = RolesOf(user) }, before), ct);
        }, cancellationToken);
    }

    public async Task ResetPinAsync(ResetUserPinCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.UsersManage, command.ApprovalId, cancellationToken);
        var user = await GetUserAsync(actor, command.UserId, cancellationToken);
        if (!actor.IsOwner && IsOwner(user, await roles.ListAsync(actor.TenantId, cancellationToken)))
        {
            throw new ForbiddenException(Permissions.UsersManage, "Only an owner can change an owner's PIN.");
        }

        var settings = await securitySettings.GetAsync(actor.TenantId, cancellationToken);
        Validate(() => settings.ValidatePin(command.NewPin));

        await unitOfWork.ExecuteAsync(async ct =>
        {
            user.SetPinHash(hasher.Hash(command.NewPin), clock.UtcNow);
            await outbox.EnqueueAsync(SyncEventTypes.UserUpdated, "user", user.Id, UserPayload(user), ct);
            await auditLog.AppendAsync(Audit(actor, "user.pin_reset", user, new { }), ct);
        }, cancellationToken);
    }

    public async Task SetPasswordAsync(SetUserPasswordCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.UsersManage, command.ApprovalId, cancellationToken);
        var user = await GetUserAsync(actor, command.UserId, cancellationToken);
        var tenantRoles = await roles.ListAsync(actor.TenantId, cancellationToken);
        if (IsOwner(user, tenantRoles) && !actor.IsOwner)
        {
            throw new ForbiddenException(Permissions.UsersManage, "Only an owner can change an owner's password.");
        }

        Validate(() =>
        {
            if (command.NewPassword is not null)
            {
                SecuritySettings.ValidatePassword(command.NewPassword);
            }
        });

        if (command.NewPassword is null && NeedsPassword(user.RoleAssignments.Select(a => a.RoleId), tenantRoles))
        {
            throw new ValidationException(PasswordRequiredMessage);
        }

        var hash = command.NewPassword is null ? null : hasher.Hash(command.NewPassword);
        Validate(() => user.SetPasswordHash(hash, clock.UtcNow));

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await outbox.EnqueueAsync(SyncEventTypes.UserUpdated, "user", user.Id, UserPayload(user), ct);
            await auditLog.AppendAsync(Audit(actor, hash is null ? "user.password_removed" : "user.password_set", user, new { }), ct);
        }, cancellationToken);
    }

    public async Task SetActiveAsync(SetUserActiveCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.UsersManage, command.ApprovalId, cancellationToken);
        var user = await GetUserAsync(actor, command.UserId, cancellationToken);
        var tenantRoles = await roles.ListAsync(actor.TenantId, cancellationToken);

        if (!command.Active)
        {
            if (user.Id == actor.UserId)
            {
                throw new ValidationException("You can't disable your own user.");
            }

            if (IsOwner(user, tenantRoles))
            {
                if (!actor.IsOwner)
                {
                    throw new ForbiddenException(Permissions.UsersManage, "Only an owner can disable an owner.");
                }

                await EnsureAnotherActiveOwnerAsync(actor.TenantId, user.Id, tenantRoles, cancellationToken);
            }
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (command.Active)
            {
                user.Enable(clock.UtcNow);
            }
            else
            {
                user.Disable(clock.UtcNow);
            }

            await outbox.EnqueueAsync(SyncEventTypes.UserUpdated, "user", user.Id, UserPayload(user), ct);
            await auditLog.AppendAsync(Audit(actor, command.Active ? "user.enabled" : "user.disabled", user, new { }), ct);
        }, cancellationToken);
    }

    public async Task UnlockAsync(UnlockUserCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SecurityUnlockUser, command.ApprovalId, cancellationToken);
        var user = await GetUserAsync(actor, command.UserId, cancellationToken);

        await unitOfWork.ExecuteAsync(async ct =>
        {
            user.Unlock();
            await auditLog.AppendAsync(Audit(actor, "user.unlocked", user, new { method = "manager" }), ct);
        }, cancellationToken);
    }

    public async Task ChangeOwnPinAsync(ChangeOwnPinCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = authorization.RequireSignedIn();
        var user = await GetUserAsync(actor, actor.UserId, cancellationToken);
        var settings = await securitySettings.GetAsync(actor.TenantId, cancellationToken);
        if (user.PinHash is null || hasher.Verify(user.PinHash, command.CurrentPin ?? string.Empty) == CredentialCheck.Failed)
        {
            throw new ValidationException("The current PIN is wrong.");
        }

        Validate(() => settings.ValidatePin(command.NewPin));
        await unitOfWork.ExecuteAsync(async ct =>
        {
            user.SetPinHash(hasher.Hash(command.NewPin), clock.UtcNow);
            await outbox.EnqueueAsync(SyncEventTypes.UserUpdated, "user", user.Id, UserPayload(user), ct);
            await auditLog.AppendAsync(Audit(actor, "user.pin_changed", user, new { }), ct);
        }, cancellationToken);
    }

    public async Task ChangeOwnPasswordAsync(ChangeOwnPasswordCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = authorization.RequireSignedIn();
        var user = await GetUserAsync(actor, actor.UserId, cancellationToken);
        if (user.PasswordHash is not null &&
            hasher.Verify(user.PasswordHash, command.CurrentPassword ?? string.Empty) == CredentialCheck.Failed)
        {
            throw new ValidationException("The current password is wrong.");
        }

        Validate(() => SecuritySettings.ValidatePassword(command.NewPassword));
        await unitOfWork.ExecuteAsync(async ct =>
        {
            user.SetPasswordHash(hasher.Hash(command.NewPassword), clock.UtcNow);
            await outbox.EnqueueAsync(SyncEventTypes.UserUpdated, "user", user.Id, UserPayload(user), ct);
            await auditLog.AppendAsync(Audit(actor, "user.password_changed", user, new { }), ct);
        }, cancellationToken);
    }

    /// <summary>Sync payload. Never contains PIN or password hashes (docs/SPRINT-02.md, open question 1).</summary>
    internal static object UserPayload(User u) => new
    {
        u.Id,
        u.TenantId,
        u.Username,
        u.DisplayName,
        Status = u.Status.ToString(),
        Branches = u.Branches.Select(b => b.BranchId).ToList(),
        Roles = RolesOf(u),
        u.RowVersion,
        u.UpdatedAt,
    };

    internal static List<RoleAssignmentInput> RolesOf(User u) =>
        u.RoleAssignments.Select(r => new RoleAssignmentInput(r.RoleId, r.BranchId)).ToList();

    internal static bool IsOwner(User user, IReadOnlyList<Role> tenantRoles) =>
        user.RoleAssignments.Any(a => tenantRoles.Any(r => r.Id == a.RoleId && r.IsOwner));

    private static UserSummary ToSummary(User u) => new(
        u.Id, u.Username, u.DisplayName, u.IsActive, u.IsLocked, u.PasswordHash is not null, u.LastSignInAt,
        u.Branches.Select(b => b.BranchId).ToList(), RolesOf(u));

    private async Task ApplyAccessAsync(User user, Actor actor, IReadOnlyList<Guid> branchIds, IReadOnlyList<RoleAssignmentInput> assignments,
        IReadOnlyList<Role> tenantRoles, DateTimeOffset now, CancellationToken ct)
    {
        var tenantBranches = await branches.ListAsync(actor.TenantId, ct);
        if (branchIds.Any(id => tenantBranches.All(b => b.Id != id)))
        {
            throw new ValidationException("Unknown branch.");
        }

        foreach (var a in assignments)
        {
            var role = tenantRoles.FirstOrDefault(r => r.Id == a.RoleId) ?? throw new ValidationException("Unknown role.");
            if (role.Status != RoleStatus.Active)
            {
                throw new ValidationException($"The role '{role.Name}' is disabled.");
            }

            if (role.IsOwner && !actor.IsOwner)
            {
                throw new ForbiddenException(Permissions.UsersManage, "Only an owner can give the Owner role.");
            }

            if (role.IsOwner && a.BranchId is not null)
            {
                throw new ValidationException("The Owner role always applies to every branch.");
            }
        }

        user.SetBranches(branchIds, now);
        user.SetRoles(assignments.Select(a => (a.RoleId, a.BranchId)), now);
    }

    private const string PasswordRequiredMessage = "Owners and admins need a password (at least 10 characters).";

    private static bool NeedsPassword(IEnumerable<Guid> roleIds, IReadOnlyList<Role> tenantRoles) =>
        roleIds.Any(id => tenantRoles.Any(r => r.Id == id && r.IsSystem && r.Code is SystemRoles.Owner or SystemRoles.Admin));

    private static void RequirePasswordForAdmins(User user, IReadOnlyList<Role> tenantRoles)
    {
        if (user.PasswordHash is null && NeedsPassword(user.RoleAssignments.Select(a => a.RoleId), tenantRoles))
        {
            throw new DomainException(PasswordRequiredMessage);
        }
    }

    private async Task EnsureAnotherActiveOwnerAsync(Guid tenantId, Guid userId, IReadOnlyList<Role> tenantRoles, CancellationToken ct)
    {
        var all = await users.ListAsync(tenantId, ct);
        if (!all.Any(u => u.Id != userId && u.IsActive && IsOwner(u, tenantRoles)))
        {
            throw new ValidationException("The business needs at least one active owner.");
        }
    }

    private async Task<User> GetUserAsync(Actor actor, Guid userId, CancellationToken ct)
    {
        var user = await users.GetAsync(userId, ct);
        return user is null || user.TenantId != actor.TenantId ? throw new ValidationException("User not found.") : user;
    }

    private static void Validate(Action action)
    {
        try
        {
            action();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }

    private static AuditEntry Audit(Actor actor, string action, User user, object newValues, object? oldValues = null) =>
        new(action, "user", user.Id, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
            oldValues is null ? null : AuditJson.Of(oldValues),
            AuditJson.Of(new { values = newValues, approvedBy = actor.ApprovedBy }));
}
