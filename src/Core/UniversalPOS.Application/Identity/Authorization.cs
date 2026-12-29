using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Identity;

/// <summary>Who is doing a command, and who approved it if the user lacked the permission.</summary>
public sealed record Actor(Guid UserId, Guid TenantId, Guid BranchId, Guid DeviceId, bool IsOwner, Guid? ApprovedBy = null);

public interface IAuthorizationService
{
    /// <summary>
    /// Returns the actor if the signed-in user has <paramref name="permission"/> at the active branch, or
    /// presents a valid manager approval for it. Throws <see cref="NotSignedInException"/>,
    /// <see cref="ApprovalRequiredException"/> or <see cref="ForbiddenException"/> otherwise.
    /// Call it <b>before</b> opening the command's unit of work: a denial writes its audit entry in its own
    /// transaction so the entry survives the failed command.
    /// </summary>
    Task<Actor> EnsureAsync(string permission, Guid? approvalId = null, CancellationToken cancellationToken = default);

    /// <summary>The signed-in, unlocked user, for commands that need no permission (own PIN change).</summary>
    Actor RequireSignedIn();
}

/// <summary>Effective permissions of a user at a branch, read fresh from the database.</summary>
public sealed class PermissionResolver(IUserRepository users, IRoleRepository roles, LicenceGate licences)
{
    public async Task<EffectivePermissions> ResolveAsync(Guid userId, Guid branchId, CancellationToken cancellationToken = default)
    {
        var user = await users.GetAsync(userId, cancellationToken);
        if (user is null || !user.IsActive || user.IsLocked)
        {
            return EffectivePermissions.None;
        }

        return await ResolveAsync(user, branchId, cancellationToken);
    }

    public async Task<EffectivePermissions> ResolveAsync(User user, Guid branchId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var notInPlan = await licences.NotInPlanAsync(cancellationToken);
        var allRoles = await roles.ListAsync(user.TenantId, cancellationToken);
        var ownerAnywhere = user.RoleAssignments
            .Select(a => allRoles.FirstOrDefault(r => r.Id == a.RoleId))
            .Any(r => r is { IsOwner: true, Status: RoleStatus.Active });

        if (!ownerAnywhere && !user.HasBranch(branchId))
        {
            return EffectivePermissions.None;
        }

        if (ownerAnywhere)
        {
            return new EffectivePermissions(true, true, Permissions.All.Select(p => p.Key).ToHashSet(), notInPlan);
        }

        var keys = user.RoleIdsAt(branchId)
            .Select(id => allRoles.FirstOrDefault(r => r.Id == id))
            .Where(r => r is { Status: RoleStatus.Active })
            .SelectMany(r => r!.PermissionKeys)
            .ToHashSet(StringComparer.Ordinal);
        return new EffectivePermissions(true, false, keys, notInPlan);
    }
}

public sealed record EffectivePermissions(bool HasBranchAccess, bool IsOwner, IReadOnlySet<string> Keys,
    IReadOnlySet<string>? NotInPlan = null)
{
    public static EffectivePermissions None { get; } = new(false, false, new HashSet<string>());

    public bool Has(string permission) => NotInPlan?.Contains(permission) != true && (IsOwner || Keys.Contains(permission));
}

public sealed class AuthorizationService(
    ICurrentSession session,
    PermissionResolver resolver,
    IApprovalStore approvals,
    DeviceAccessState access,
    LicenceGate licences,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IClock clock) : IAuthorizationService
{
    public Actor RequireSignedIn()
    {
        var s = session.Current;
        if (s is null || session.IsLocked)
        {
            throw new NotSignedInException();
        }

        return new Actor(s.UserId, s.TenantId, s.BranchId, s.DeviceId, s.IsOwner);
    }

    public async Task<Actor> EnsureAsync(string permission, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var definition = Permissions.Find(permission)
                         ?? throw new ArgumentException($"Unknown permission '{permission}'.", nameof(permission));
        var actor = RequireSignedIn();

        if (!definition.ReadOnly && await access.IsReadOnlyAsync(actor.TenantId, cancellationToken))
        {
            await AuditDeniedAsync(actor, permission, "device_read_only", cancellationToken);
            throw new ForbiddenException(permission, await access.GetMovedAtAsync(cancellationToken) is not null
                ? "This device's data was moved to another device, so it is now read-only. You can still view and export records."
                : "The cloud no longer accepts this device, so it is now read-only. The owner can reconnect it in App settings › Cloud account.");
        }

        // Before roles and approvals: no manager can approve what the plan leaves out.
        if (await licences.RefusalAsync(permission, cancellationToken) is { } refusal)
        {
            throw new ForbiddenException(permission, refusal);
        }

        var effective = await resolver.ResolveAsync(actor.UserId, actor.BranchId, cancellationToken);
        if (effective.Has(permission))
        {
            return actor with { IsOwner = effective.IsOwner };
        }

        if (approvalId is { } id)
        {
            var grant = approvals.TryConsume(id, permission, actor.UserId, clock.UtcNow);
            if (grant is not null)
            {
                return actor with { ApprovedBy = grant.ApproverId };
            }

            await AuditDeniedAsync(actor, permission, "approval_invalid", cancellationToken);
            throw new ForbiddenException(permission, "The manager's approval has expired or was already used. Ask again.");
        }

        if (definition.Approvable)
        {
            throw new ApprovalRequiredException(permission);
        }

        await AuditDeniedAsync(actor, permission, "not_permitted", cancellationToken);
        throw new ForbiddenException(permission, "You are not allowed to do this.");
    }

    private Task AuditDeniedAsync(Actor actor, string permission, string reason, CancellationToken ct) =>
        unitOfWork.ExecuteAsync(c => auditLog.AppendAsync(new AuditEntry(
            "permission.denied", "user", actor.UserId, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
            NewValues: AuditJson.Of(new { permission, reason })), c), ct);
}

/// <summary>Read-only state of the device after remote revocation (docs/SECURITY.md §3).</summary>
public sealed class DeviceAccessState(IAppSettingsRepository settings, ISecuritySettingsRepository securitySettings, IClock clock)
{
    public async Task<DateTimeOffset?> GetRevokedAtAsync(CancellationToken cancellationToken = default) =>
        DateTimeOffset.TryParse(await settings.GetAsync(AppSettingKeys.CloudRevokedAt, cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToUniversalTime()
            : null;

    /// <summary>When this device's data was moved to another device (Sprint 09); it stays read-only from then on.</summary>
    public async Task<DateTimeOffset?> GetMovedAtAsync(CancellationToken cancellationToken = default) =>
        DateTimeOffset.TryParse(await settings.GetAsync(AppSettingKeys.DeviceMovedAt, cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToUniversalTime()
            : null;

    /// <summary>When a device the cloud no longer accepts becomes (or became) read-only; null while it is accepted.</summary>
    public async Task<DateTimeOffset?> GetReadOnlyAtAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await GetRevokedAtAsync(cancellationToken) is { } revokedAt
            ? revokedAt.AddHours((await securitySettings.GetAsync(tenantId, cancellationToken)).RevokedGraceHours)
            : null;

    public async Task<bool> IsReadOnlyAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        if (await GetMovedAtAsync(cancellationToken) is not null)
        {
            return true;
        }

        return await GetReadOnlyAtAsync(tenantId, cancellationToken) is { } readOnlyAt && clock.UtcNow >= readOnlyAt;
    }
}
