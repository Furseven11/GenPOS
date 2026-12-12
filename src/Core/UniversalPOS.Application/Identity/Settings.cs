using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Identity;

public sealed record UpdateSecuritySettingsCommand(
    int MaxFailedAttempts,
    int AutoLockMinutes,
    int MinPinLength,
    int ApprovalValidSeconds,
    int RevokedGraceHours,
    SignInStyle SignInStyle,
    Guid? ApprovalId = null);

public sealed class SecuritySettingsHandler(
    IAuthorizationService authorization,
    DeviceContextReader deviceContext,
    ISecuritySettingsRepository settings,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog)
{
    /// <summary>Needs no session: the sign-in screen and auto-lock read it.</summary>
    public async Task<SecuritySettings> GetAsync(CancellationToken cancellationToken = default)
    {
        var context = await deviceContext.GetAsync(cancellationToken);
        return context is null ? SecuritySettings.Default : await settings.GetAsync(context.TenantId, cancellationToken);
    }

    public async Task UpdateAsync(UpdateSecuritySettingsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SettingsEdit, command.ApprovalId, cancellationToken);
        var before = await settings.GetAsync(actor.TenantId, cancellationToken);

        SecuritySettings updated;
        try
        {
            updated = new SecuritySettings(command.MaxFailedAttempts, command.AutoLockMinutes, command.MinPinLength,
                command.ApprovalValidSeconds, command.RevokedGraceHours, command.SignInStyle);
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await settings.SaveAsync(actor.TenantId, updated, actor.UserId, ct);
            await outbox.EnqueueAsync(SyncEventTypes.SecuritySettingsUpdated, "security_settings", actor.TenantId,
                new { actor.TenantId, Settings = updated }, ct);
            await auditLog.AppendAsync(new AuditEntry("settings.security_updated", "security_settings", actor.TenantId,
                actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, AuditJson.Of(before),
                AuditJson.Of(new { values = updated, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }
}

public sealed class AuditLogViewer(IAuthorizationService authorization, IAuditLogQueries queries)
{
    public async Task<IReadOnlyList<AuditLogItem>> ListAsync(AuditLogQuery query, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(Permissions.AuditView, approvalId, cancellationToken);
        return await queries.ListAsync(query with { Take = Math.Clamp(query.Take, 1, 1000) }, cancellationToken);
    }
}
