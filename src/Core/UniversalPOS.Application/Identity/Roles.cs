using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Identity;

public sealed record RoleSummary(Guid Id, string Code, string Name, bool IsSystem, bool IsOwner, bool IsActive,
    IReadOnlyList<string> Permissions);

public sealed record CreateRoleCommand(string Code, string Name, IReadOnlyList<string> Permissions, Guid? ApprovalId = null);

public sealed record UpdateRoleCommand(Guid RoleId, string Name, IReadOnlyList<string> Permissions, Guid? ApprovalId = null);

public sealed record SetRoleActiveCommand(Guid RoleId, bool Active, Guid? ApprovalId = null);

public sealed class RoleManagementHandler(
    IAuthorizationService authorization,
    IRoleRepository roles,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    /// <summary>Any signed-in user may read the role list (needed to show who can approve what).</summary>
    public async Task<IReadOnlyList<RoleSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var list = await roles.ListAsync(actor.TenantId, cancellationToken);
        return list.OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => new RoleSummary(r.Id, r.Code, r.Name, r.IsSystem, r.IsOwner, r.Status == RoleStatus.Active, r.PermissionKeys))
            .ToList();
    }

    public async Task<Guid> CreateAsync(CreateRoleCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.RolesManage, command.ApprovalId, cancellationToken);
        EnsureOwnerOnlyPermissions(actor, command.Permissions);
        var existing = await roles.ListAsync(actor.TenantId, cancellationToken);

        Role role;
        try
        {
            role = new Role(ids.NewId(), actor.TenantId, command.Code, command.Name, isSystem: false, command.Permissions,
                clock.UtcNow, actor.UserId);
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        if (existing.Any(r => r.Code == role.Code))
        {
            throw new ValidationException($"A role with code '{role.Code}' already exists.");
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            roles.Add(role);
            await outbox.EnqueueAsync(SyncEventTypes.RoleCreated, "role", role.Id, Payload(role), ct);
            await auditLog.AppendAsync(Audit(actor, "role.created", role, new { role.Code, role.Name, permissions = role.PermissionKeys }), ct);
        }, cancellationToken);
        return role.Id;
    }

    public async Task UpdateAsync(UpdateRoleCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.RolesManage, command.ApprovalId, cancellationToken);
        EnsureOwnerOnlyPermissions(actor, command.Permissions);
        var role = await GetAsync(actor, command.RoleId, cancellationToken);
        var before = new { role.Name, permissions = role.PermissionKeys };

        try
        {
            if (!role.IsSystem && role.Name != command.Name)
            {
                role.Rename(command.Name, clock.UtcNow);
            }

            role.SetPermissions(command.Permissions, clock.UtcNow);
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await outbox.EnqueueAsync(SyncEventTypes.RoleUpdated, "role", role.Id, Payload(role), ct);
            await auditLog.AppendAsync(Audit(actor, "role.updated", role, new { role.Name, permissions = role.PermissionKeys }, before), ct);
        }, cancellationToken);
    }

    public async Task SetActiveAsync(SetRoleActiveCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.RolesManage, command.ApprovalId, cancellationToken);
        var role = await GetAsync(actor, command.RoleId, cancellationToken);
        try
        {
            if (command.Active)
            {
                role.Enable(clock.UtcNow);
            }
            else
            {
                role.Disable(clock.UtcNow);
            }
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await outbox.EnqueueAsync(SyncEventTypes.RoleUpdated, "role", role.Id, Payload(role), ct);
            await auditLog.AppendAsync(Audit(actor, command.Active ? "role.enabled" : "role.disabled", role, new { }), ct);
        }, cancellationToken);
    }

    internal static object Payload(Role r) => new
    {
        r.Id,
        r.TenantId,
        r.Code,
        r.Name,
        r.IsSystem,
        Status = r.Status.ToString(),
        Permissions = r.PermissionKeys,
        r.RowVersion,
        r.UpdatedAt,
    };

    /// <summary>Only an owner may hand out the permission to link the business to a cloud account.</summary>
    private static void EnsureOwnerOnlyPermissions(Actor actor, IReadOnlyList<string> permissions)
    {
        if (!actor.IsOwner && permissions.Contains(Permissions.BusinessLink))
        {
            throw new ForbiddenException(Permissions.RolesManage, "Only an owner can give the permission to link the business.");
        }
    }

    private async Task<Role> GetAsync(Actor actor, Guid roleId, CancellationToken ct)
    {
        var role = await roles.GetAsync(roleId, ct);
        return role is null || role.TenantId != actor.TenantId ? throw new ValidationException("Role not found.") : role;
    }

    private static AuditEntry Audit(Actor actor, string action, Role role, object newValues, object? oldValues = null) =>
        new(action, "role", role.Id, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
            oldValues is null ? null : AuditJson.Of(oldValues), AuditJson.Of(new { values = newValues, approvedBy = actor.ApprovedBy }));
}
