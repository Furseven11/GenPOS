using System.Collections.Concurrent;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Identity;

/// <summary>A manager's single-use approval for one permission, for one requesting user, for a short time.</summary>
public sealed record ApprovalGrant(Guid Id, string Permission, Guid RequesterId, Guid ApproverId, DateTimeOffset ExpiresAt);

public interface IApprovalStore
{
    void Add(ApprovalGrant grant);

    /// <summary>Removes and returns the grant if it matches and has not expired; otherwise null.</summary>
    ApprovalGrant? TryConsume(Guid id, string permission, Guid requesterId, DateTimeOffset now);
}

/// <summary>Approvals live in memory only: they last minutes and must not survive a restart.</summary>
public sealed class InMemoryApprovalStore : IApprovalStore
{
    private readonly ConcurrentDictionary<Guid, ApprovalGrant> _grants = new();

    public void Add(ApprovalGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        _grants[grant.Id] = grant;
    }

    public ApprovalGrant? TryConsume(Guid id, string permission, Guid requesterId, DateTimeOffset now)
    {
        if (!_grants.TryRemove(id, out var grant))
        {
            return null;
        }

        return grant.Permission == permission && grant.RequesterId == requesterId && now < grant.ExpiresAt ? grant : null;
    }
}

public sealed class ApprovalService(
    ICurrentSession session,
    IUserRepository users,
    PermissionResolver resolver,
    ICredentialHasher hasher,
    ISecuritySettingsRepository securitySettings,
    IApprovalStore approvals,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    /// <summary>
    /// A manager enters their username and PIN on the requesting user's screen. Wrong PINs count towards the
    /// manager's own lockout. Returns the approval id to pass to the command.
    /// </summary>
    public async Task<ApprovalGrant> ApproveAsync(string permission, string approverUsername, string approverPin,
        CancellationToken cancellationToken = default)
    {
        if (!Permissions.IsKnown(permission))
        {
            throw new ArgumentException($"Unknown permission '{permission}'.", nameof(permission));
        }

        var requester = session.Current;
        if (requester is null || session.IsLocked)
        {
            throw new NotSignedInException();
        }

        var settings = await securitySettings.GetAsync(requester.TenantId, cancellationToken);
        var approver = await FindAsync(requester.TenantId, approverUsername, cancellationToken);
        var now = clock.UtcNow;

        if (approver is null || approver.PinHash is null)
        {
            hasher.Verify(SignInHandler.DummyHash, approverPin ?? string.Empty);
            await DeniedAsync(requester, null, permission, "invalid_credentials", cancellationToken);
            throw new SignInFailedException(SignInFailureReason.InvalidCredentials);
        }

        if (!approver.IsActive || approver.IsLocked)
        {
            await DeniedAsync(requester, approver.Id, permission, approver.IsLocked ? "approver_locked" : "approver_disabled",
                cancellationToken);
            throw new SignInFailedException(approver.IsLocked ? SignInFailureReason.LockedOut : SignInFailureReason.Disabled);
        }

        if (hasher.Verify(approver.PinHash, approverPin ?? string.Empty) == CredentialCheck.Failed)
        {
            var outcome = approver.RecordFailedSignIn(settings.MaxFailedAttempts, now);
            await DeniedAsync(requester, approver.Id, permission,
                outcome == SignInFailureOutcome.LockedNow ? "approver_locked_now" : "invalid_credentials", cancellationToken,
                lockedOut: outcome == SignInFailureOutcome.LockedNow ? approver : null);
            throw new SignInFailedException(SignInFailureReason.InvalidCredentials);
        }

        if (approver.Id == requester.UserId)
        {
            await DeniedAsync(requester, approver.Id, permission, "self_approval", cancellationToken);
            throw new ForbiddenException(permission, "You can't approve your own request. Ask another manager.");
        }

        var effective = await resolver.ResolveAsync(approver, requester.BranchId, cancellationToken);
        if (!effective.Has(permission))
        {
            await DeniedAsync(requester, approver.Id, permission, "approver_not_permitted", cancellationToken);
            throw new ForbiddenException(permission, "That user can't approve this.");
        }

        var grant = new ApprovalGrant(ids.NewId(), permission, requester.UserId, approver.Id,
            now.AddSeconds(settings.ApprovalValidSeconds));

        await unitOfWork.ExecuteAsync(async ct =>
        {
            approver.Unlock(); // a correct PIN resets the approver's failed-attempt counter
            await auditLog.AppendAsync(new AuditEntry(
                "approval.granted", "user", requester.UserId, requester.TenantId, requester.BranchId, requester.DeviceId,
                approver.Id, NewValues: AuditJson.Of(new { permission, requester = requester.UserId, approver = approver.Id })), ct);
        }, cancellationToken);

        approvals.Add(grant);
        return grant;
    }

    private async Task<User?> FindAsync(Guid tenantId, string username, CancellationToken ct)
    {
        string normalized;
        try
        {
            normalized = User.NormalizeUsername(username);
        }
        catch (DomainException)
        {
            return null;
        }

        return await users.GetByUsernameAsync(tenantId, normalized, ct);
    }

    private Task DeniedAsync(SessionInfo requester, Guid? approverId, string permission, string reason, CancellationToken ct,
        User? lockedOut = null) =>
        unitOfWork.ExecuteAsync(async c =>
        {
            await auditLog.AppendAsync(new AuditEntry(
                "approval.denied", "user", requester.UserId, requester.TenantId, requester.BranchId, requester.DeviceId,
                approverId, NewValues: AuditJson.Of(new { permission, reason, requester = requester.UserId, approver = approverId })), c);
            if (lockedOut is not null)
            {
                await auditLog.AppendAsync(new AuditEntry(
                    "user.locked_out", "user", lockedOut.Id, requester.TenantId, requester.BranchId, requester.DeviceId,
                    lockedOut.Id), c);
            }
        }, ct);
}
