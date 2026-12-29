using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Identity;

public sealed record BusinessProfileDetails(Guid TenantId, string Code, string LegalName, string? TradeName, string? BusinessType,
    string CurrencyCode, string TimeZone, bool IsLinkedToCloud);

public sealed record BranchSummary(Guid Id, string Code, string Name, string? Address, bool IsActive, bool IsCurrent);

public sealed record UpdateBusinessProfileCommand(string LegalName, string? TradeName, string? BusinessType, Guid? ApprovalId = null);

public sealed record CreateBranchCommand(string Code, string Name, string? Address, Guid? ApprovalId = null);

public sealed record UpdateBranchCommand(Guid BranchId, string Name, string? Address, Guid? ApprovalId = null);

public sealed record CloseBranchCommand(Guid BranchId, Guid? ApprovalId = null);

/// <summary>Business profile and stores (branches).</summary>
public sealed class BusinessAdministrationHandler(
    IAuthorizationService authorization,
    ITenantRepository tenants,
    IBusinessProfileRepository profiles,
    IBranchRepository branches,
    IDeviceRepository devices,
    Licensing.LicenceGate licences,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public async Task<BusinessProfileDetails> GetProfileAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var tenant = await tenants.GetAsync(actor.TenantId, cancellationToken) ?? throw new ValidationException("Business not found.");
        var profile = await profiles.GetByTenantAsync(actor.TenantId, cancellationToken)
                      ?? throw new ValidationException("Business profile not found.");
        return new(tenant.Id, tenant.Code, profile.LegalName, profile.TradeName, profile.BusinessType, profile.CurrencyCode,
            profile.TimeZone, tenant.IsLinkedToCloud);
    }

    public async Task<IReadOnlyList<BranchSummary>> ListBranchesAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var list = await branches.ListAsync(actor.TenantId, cancellationToken);
        return list.OrderBy(b => b.Code, StringComparer.Ordinal)
            .Select(b => new BranchSummary(b.Id, b.Code, b.Name, b.Address, b.Status == BranchStatus.Active, b.Id == actor.BranchId))
            .ToList();
    }

    public async Task UpdateProfileAsync(UpdateBusinessProfileCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.BusinessEdit, command.ApprovalId, cancellationToken);
        var tenant = await tenants.GetAsync(actor.TenantId, cancellationToken) ?? throw new ValidationException("Business not found.");
        var profile = await profiles.GetByTenantAsync(actor.TenantId, cancellationToken)
                      ?? throw new ValidationException("Business profile not found.");
        var before = new { profile.LegalName, profile.TradeName, profile.BusinessType };

        Validate(() =>
        {
            profile.Update(command.LegalName, command.TradeName, command.BusinessType, clock.UtcNow);
            tenant.Rename(profile.DisplayName, clock.UtcNow);
        });

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await outbox.EnqueueAsync(SyncEventTypes.BusinessProfileUpdated, "business_profile", profile.Id, new
            {
                profile.Id,
                profile.TenantId,
                profile.LegalName,
                profile.TradeName,
                profile.BusinessType,
                profile.RowVersion,
                profile.UpdatedAt,
            }, ct);
            await auditLog.AppendAsync(new AuditEntry("business.profile_updated", "business_profile", profile.Id, actor.TenantId,
                actor.BranchId, actor.DeviceId, actor.UserId, AuditJson.Of(before),
                AuditJson.Of(new { values = new { profile.LegalName, profile.TradeName, profile.BusinessType }, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    public async Task<Guid> CreateBranchAsync(CreateBranchCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.BranchesManage, command.ApprovalId, cancellationToken);
        var existing = await branches.ListAsync(actor.TenantId, cancellationToken);
        await licences.EnsureRoomForStoreAsync(existing.Count(b => b.Status == BranchStatus.Active), cancellationToken);
        var profile = await profiles.GetByTenantAsync(actor.TenantId, cancellationToken);

        Branch branch = null!;
        Validate(() => branch = new Branch(ids.NewId(), actor.TenantId, command.Code, command.Name, command.Address, clock.UtcNow,
            profile?.TimeZone ?? BusinessProfile.DefaultTimeZone, actor.UserId));
        if (existing.Any(b => b.Code == branch.Code))
        {
            throw new ValidationException($"A branch with code '{branch.Code}' already exists.");
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            branches.Add(branch);
            await outbox.EnqueueAsync(SyncEventTypes.BranchCreated, "branch", branch.Id, BranchPayload(branch), ct);
            await auditLog.AppendAsync(BranchAudit(actor, "branch.created", branch, new { branch.Code, branch.Name, branch.Address }), ct);
        }, cancellationToken);
        return branch.Id;
    }

    public async Task UpdateBranchAsync(UpdateBranchCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.BranchesManage, command.ApprovalId, cancellationToken);
        var branch = await GetBranchAsync(actor, command.BranchId, cancellationToken);
        var before = new { branch.Name, branch.Address };
        Validate(() => branch.Update(command.Name, command.Address, clock.UtcNow));

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await outbox.EnqueueAsync(SyncEventTypes.BranchUpdated, "branch", branch.Id, BranchPayload(branch), ct);
            await auditLog.AppendAsync(BranchAudit(actor, "branch.updated", branch, new { branch.Name, branch.Address }, before), ct);
        }, cancellationToken);
    }

    public async Task CloseBranchAsync(CloseBranchCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.BranchesManage, command.ApprovalId, cancellationToken);
        var branch = await GetBranchAsync(actor, command.BranchId, cancellationToken);
        if (branch.Id == actor.BranchId || await devices.AnyInBranchAsync(branch.Id, cancellationToken))
        {
            throw new ValidationException("A branch that still has devices can't be closed. Move or retire its devices first.");
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            branch.Deactivate(clock.UtcNow);
            await outbox.EnqueueAsync(SyncEventTypes.BranchUpdated, "branch", branch.Id, BranchPayload(branch), ct);
            await auditLog.AppendAsync(BranchAudit(actor, "branch.closed", branch, new { }), ct);
        }, cancellationToken);
    }

    internal static object BranchPayload(Branch b) => new
    {
        b.Id,
        b.TenantId,
        b.Code,
        b.Name,
        b.Address,
        b.TimeZone,
        Status = b.Status.ToString(),
        b.RowVersion,
        b.UpdatedAt,
    };

    private async Task<Branch> GetBranchAsync(Actor actor, Guid branchId, CancellationToken ct)
    {
        var branch = await branches.GetAsync(branchId, ct);
        return branch is null || branch.TenantId != actor.TenantId ? throw new ValidationException("Branch not found.") : branch;
    }

    private static AuditEntry BranchAudit(Actor actor, string action, Branch branch, object newValues, object? oldValues = null) =>
        new(action, "branch", branch.Id, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
            oldValues is null ? null : AuditJson.Of(oldValues), AuditJson.Of(new { values = newValues, approvedBy = actor.ApprovedBy }));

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
}
