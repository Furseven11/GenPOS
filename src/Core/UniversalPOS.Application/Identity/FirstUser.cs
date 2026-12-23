using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Identity;

/// <summary>Seeds system roles and default security settings for a tenant on this device.</summary>
public sealed class IdentitySeeder(IRoleRepository roles, ISecuritySettingsRepository settings, IOutboxWriter outbox,
    IIdGenerator ids)
{
    /// <summary>Must run inside a unit of work. Creates only what is missing; returns roles by code.</summary>
    public async Task<IReadOnlyDictionary<string, Role>> EnsureAsync(Guid tenantId, DateTimeOffset now, IReadOnlyList<Role>? existing,
        CancellationToken ct)
    {
        var result = new Dictionary<string, Role>(StringComparer.Ordinal);
        existing ??= await roles.ListAsync(tenantId, ct);
        foreach (var (code, name, permissions) in SystemRoles.Defaults)
        {
            var role = existing.FirstOrDefault(r => r.Code == code);
            if (role is null)
            {
                role = new Role(ids.NewId(), tenantId, code, name, isSystem: true, permissions, now);
                roles.Add(role);
                await outbox.EnqueueAsync(SyncEventTypes.RoleCreated, "role", role.Id, RoleManagementHandler.Payload(role), ct);
            }
            else if (!role.IsSystem)
            {
                role.RestoreSystem();
            }

            result[code] = role;
        }

        if (existing.Count == 0)
        {
            await settings.SaveAsync(tenantId, SecuritySettings.Default, null, ct);
        }

        return result;
    }
}

public sealed record FirstUserInput(string Username, string DisplayName, string Pin, string Password);

public enum StartupState
{
    /// <summary>No business on this device: show First run.</summary>
    NotSetUp = 1,

    /// <summary>Business exists but nobody can sign in yet (Sprint 01 install or joined device): show the first-user screen.</summary>
    NeedsFirstUser = 2,

    /// <summary>Show sign-in.</summary>
    Ready = 3,
}

/// <summary>
/// Creates the first user of this device: the Owner for a business created here (including Sprint 01 installs
/// that had no users). A device that joined a cloud account is set up by its Owner (<see cref="JoinedOwnerHandler"/>); it gets a
/// store Admin here only when the cloud has no Owner to download.
/// </summary>
public sealed class FirstUserHandler(
    DeviceContextReader deviceContext,
    IAppSettingsRepository appSettings,
    IUserRepository users,
    IRoleRepository roles,
    IBranchRepository branches,
    IdentitySeeder seeder,
    Catalog.CatalogSeeder catalogSeeder,
    ICredentialHasher hasher,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public async Task<StartupState> GetStartupStateAsync(CancellationToken cancellationToken = default)
    {
        var context = await deviceContext.GetAsync(cancellationToken);
        if (context is null)
        {
            return StartupState.NotSetUp;
        }

        return await NeedsFirstUserAsync(context.TenantId, cancellationToken) ? StartupState.NeedsFirstUser : StartupState.Ready;
    }

    /// <summary>
    /// A joined device downloads the business's people before anyone is set up on it, so there it counts whether anybody ever had
    /// a PIN or password here. Someone who signed in before counts too: a reset from the portal must not reopen the set-up.
    /// </summary>
    internal async Task<bool> NeedsFirstUserAsync(Guid tenantId, CancellationToken ct) =>
        await IsJoinedDeviceAsync(ct)
            ? (await users.ListAsync(tenantId, ct)).All(u => u.PinHash is null && u.PasswordHash is null && u.LastSignInAt is null)
            : !await users.AnyAsync(tenantId, ct);

    /// <summary>True when the first user will be a store Admin (joined device) rather than the Owner.</summary>
    public async Task<bool> IsJoinedDeviceAsync(CancellationToken cancellationToken = default) =>
        string.Equals(await appSettings.GetAsync(AppSettingKeys.JoinedExistingAccount, cancellationToken), "true",
            StringComparison.Ordinal);

    public async Task<Guid> CreateAsync(FirstUserInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var context = await deviceContext.GetRequiredAsync(cancellationToken);
        var joined = await IsJoinedDeviceAsync(cancellationToken);
        Guid userId = default;

        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (!await NeedsFirstUserAsync(context.TenantId, ct))
            {
                throw new ValidationException("This device already has users. Sign in instead.");
            }

            if (joined)
            {
                await EnsureNoOwnerAndFreeUsernameAsync(context.TenantId, input.Username, ct);
            }

            var tenantBranches = await branches.ListAsync(context.TenantId, ct);
            userId = await CreateFirstUserCoreAsync(context.TenantId, context.BranchId, context.DeviceId,
                joined ? null : tenantBranches.Select(b => b.Id).ToList(), input, joined, ct);
        }, cancellationToken);

        return userId;
    }

    private async Task EnsureNoOwnerAndFreeUsernameAsync(Guid tenantId, string username, CancellationToken ct)
    {
        var ownerRoles = (await roles.ListAsync(tenantId, ct)).Where(r => r.IsOwner).Select(r => r.Id).ToHashSet();
        var people = await users.ListAsync(tenantId, ct);
        if (people.Any(u => u.IsActive && u.RoleAssignments.Any(a => ownerRoles.Contains(a.RoleId))))
        {
            throw new ValidationException("Only the owner can set up this device. Close the app, open it again and use the owner's account.");
        }

        if (people.Any(u => string.Equals(u.Username, username?.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            throw new ValidationException("Someone in this business already has that username. Choose another one.");
        }
    }

    /// <summary>
    /// Shared with <see cref="Organization.CreateLocalBusinessHandler"/>. Runs inside the caller's unit of work.
    /// </summary>
    /// <param name="ownerBranches">All branches for an owner; null for a joined-device admin (current branch only).</param>
    internal async Task<Guid> CreateFirstUserCoreAsync(Guid tenantId, Guid branchId, Guid deviceId, IReadOnlyList<Guid>? ownerBranches,
        FirstUserInput input, bool asBranchAdmin, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var seeded = await seeder.EnsureAsync(tenantId, now, null, ct);
        await catalogSeeder.EnsureAsync(tenantId, now, ct);
        var settings = SecuritySettings.Default;

        User user;
        try
        {
            user = new User(ids.NewId(), tenantId, input.Username, input.DisplayName, now);
            settings.ValidatePin(input.Pin);
            SecuritySettings.ValidatePassword(input.Password);
            user.SetPinHash(hasher.Hash(input.Pin), now);
            user.SetPasswordHash(hasher.Hash(input.Password), now);
            if (asBranchAdmin)
            {
                user.SetBranches([branchId], now);
                user.SetRoles([(seeded[SystemRoles.Admin].Id, (Guid?)branchId)], now);
            }
            else
            {
                user.SetBranches(ownerBranches is { Count: > 0 } ? ownerBranches : [branchId], now);
                user.SetRoles([(seeded[SystemRoles.Owner].Id, (Guid?)null)], now);
            }
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        users.Add(user);
        await outbox.EnqueueAsync(SyncEventTypes.UserCreated, "user", user.Id, UserManagementHandler.UserPayload(user), ct);
        await auditLog.AppendAsync(new AuditEntry(
            asBranchAdmin ? "user.first_admin_created" : "user.owner_created", "user", user.Id, tenantId, branchId, deviceId, user.Id,
            NewValues: AuditJson.Of(new { user.Username, user.DisplayName })), ct);
        return user.Id;
    }
}
