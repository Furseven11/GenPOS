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

    /// <summary>Business exists but no users (Sprint 01 install or joined device): show "Create owner/admin account".</summary>
    NeedsFirstUser = 2,

    /// <summary>Show sign-in.</summary>
    Ready = 3,
}

/// <summary>
/// Creates the first user of this device: the Owner for a business created here (including Sprint 01 installs
/// that had no users), or a store Admin on a device that joined an existing cloud account. Signs that user in.
/// </summary>
public sealed class FirstUserHandler(
    DeviceContextReader deviceContext,
    IAppSettingsRepository appSettings,
    IUserRepository users,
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

        return await users.AnyAsync(context.TenantId, cancellationToken) ? StartupState.Ready : StartupState.NeedsFirstUser;
    }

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
            if (await users.AnyAsync(context.TenantId, ct))
            {
                throw new ValidationException("This device already has users. Sign in instead.");
            }

            var tenantBranches = await branches.ListAsync(context.TenantId, ct);
            userId = await CreateFirstUserCoreAsync(context.TenantId, context.BranchId, context.DeviceId,
                joined ? null : tenantBranches.Select(b => b.Id).ToList(), input, joined, ct);
        }, cancellationToken);

        return userId;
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
