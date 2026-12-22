using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Identity;

/// <summary>
/// Sign-in, sign-out, auto-lock and resume on this device. Works fully offline. Wrong attempts are counted
/// in the database (survive a restart) and lock the user at the configured limit.
/// </summary>
public sealed partial class SignInHandler(
    DeviceContextReader deviceContext,
    IUserRepository users,
    PermissionResolver resolver,
    ICredentialHasher hasher,
    ISecuritySettingsRepository securitySettings,
    ICurrentSession session,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IClock clock,
    ILogger<SignInHandler> logger)
{
    /// <summary>
    /// A valid PBKDF2 hash of a random value, verified when the username is unknown so that unknown users take
    /// as long as wrong PINs (no username probing by timing).
    /// </summary>
    internal const string DummyHash =
        "AQAAAAIAAYagAAAAEF+gZZXhaMvnMFasHVFvkh1Dv3VCl9IA+F6emCu5gIzd+Rrjo0Jczvu1TiEyMlkyyQ==";

    public Task<SessionInfo> SignInWithPinAsync(string username, string pin, CancellationToken cancellationToken = default) =>
        SignInAsync(username, pin, usePassword: false, cancellationToken);

    /// <summary>
    /// Password sign-in. A locked Owner may sign in with the password; that also unlocks the Owner, so a business
    /// can't be locked out of its own device.
    /// </summary>
    public Task<SessionInfo> SignInWithPasswordAsync(string username, string password, CancellationToken cancellationToken = default) =>
        SignInAsync(username, password, usePassword: true, cancellationToken);

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        var s = session.Current;
        if (s is null)
        {
            return;
        }

        await unitOfWork.ExecuteAsync(ct => auditLog.AppendAsync(
            new AuditEntry("session.signed_out", "user", s.UserId, s.TenantId, s.BranchId, s.DeviceId, s.UserId), ct),
            cancellationToken);
        session.End();
    }

    /// <summary>Auto-lock after inactivity: the user stays signed in but must re-enter the PIN.</summary>
    public async Task LockAsync(CancellationToken cancellationToken = default)
    {
        var s = session.Current;
        if (s is null || session.IsLocked)
        {
            return;
        }

        session.Lock();
        await unitOfWork.ExecuteAsync(ct => auditLog.AppendAsync(
            new AuditEntry("session.auto_locked", "user", s.UserId, s.TenantId, s.BranchId, s.DeviceId, s.UserId), ct),
            cancellationToken);
    }

    /// <summary>Unlocks the lock screen for the same user. Wrong attempts count towards lockout.</summary>
    public async Task ResumeAsync(string secret, bool usePassword = false, CancellationToken cancellationToken = default)
    {
        var s = session.Current ?? throw new NotSignedInException();
        var user = await users.GetAsync(s.UserId, cancellationToken);
        if (user is null)
        {
            session.End();
            throw new NotSignedInException();
        }

        await VerifyAsync(user, secret, usePassword, s.BranchId, s.DeviceId, cancellationToken);
        await unitOfWork.ExecuteAsync(ct => auditLog.AppendAsync(
            new AuditEntry("session.resumed", "user", s.UserId, s.TenantId, s.BranchId, s.DeviceId, s.UserId), ct),
            cancellationToken);
        session.Unlock();
    }

    private async Task<SessionInfo> SignInAsync(string username, string secret, bool usePassword, CancellationToken ct)
    {
        var context = await deviceContext.GetRequiredAsync(ct);
        var user = await FindAsync(context.TenantId, username, ct);
        if (user is null)
        {
            hasher.Verify(DummyHash, secret ?? string.Empty);
            await unitOfWork.ExecuteAsync(c => auditLog.AppendAsync(new AuditEntry(
                "session.sign_in_failed", "device", context.DeviceId, context.TenantId, context.BranchId, context.DeviceId,
                NewValues: AuditJson.Of(new { reason = "unknown_user" })), c), ct);
            throw new SignInFailedException(SignInFailureReason.InvalidCredentials);
        }

        if (session.Current is { } previous && previous.UserId != user.Id)
        {
            await SignOutAsync(ct); // switching user ends the previous session
        }

        var effective = await VerifyAsync(user, secret, usePassword, context.BranchId, context.DeviceId, ct);
        var info = new SessionInfo(user.Id, user.Username, user.DisplayName, context.TenantId, context.BranchId,
            context.DeviceId, effective.IsOwner, effective.Keys, clock.UtcNow, effective.NotInPlan);

        await unitOfWork.ExecuteAsync(c => auditLog.AppendAsync(new AuditEntry(
            "session.signed_in", "user", user.Id, context.TenantId, context.BranchId, context.DeviceId, user.Id,
            NewValues: AuditJson.Of(new { method = usePassword ? "password" : "pin" })), c), ct);

        session.Start(info);
        LogSignedIn(logger, user.Id);
        return info;
    }

    private async Task<EffectivePermissions> VerifyAsync(User user, string secret, bool usePassword, Guid branchId, Guid deviceId,
        CancellationToken ct)
    {
        var settings = await securitySettings.GetAsync(user.TenantId, ct);
        var effective = await resolver.ResolveAsync(user, branchId, ct);

        if (!user.IsActive)
        {
            await FailAsync(user, branchId, deviceId, "disabled", ct);
            throw new SignInFailedException(SignInFailureReason.Disabled);
        }

        var ownerPasswordRecovery = usePassword && effective.IsOwner;
        if (user.IsLocked && !ownerPasswordRecovery)
        {
            await FailAsync(user, branchId, deviceId, "locked", ct);
            throw new SignInFailedException(SignInFailureReason.LockedOut);
        }

        var hash = usePassword ? user.PasswordHash : user.PinHash;
        var check = hash is null ? CredentialCheck.Failed : hasher.Verify(hash, secret ?? string.Empty);
        if (hash is null)
        {
            hasher.Verify(DummyHash, secret ?? string.Empty);
        }

        if (check == CredentialCheck.Failed)
        {
            // Wrong owner passwords during recovery are audited but can't lock further (the PIN lock already applies).
            var outcome = user.RecordFailedSignIn(settings.MaxFailedAttempts, clock.UtcNow);
            await FailAsync(user, branchId, deviceId, "invalid_credentials", ct,
                lockedNow: outcome == SignInFailureOutcome.LockedNow);
            if (outcome == SignInFailureOutcome.LockedNow && session.Current?.UserId == user.Id)
            {
                session.End();
            }

            throw new SignInFailedException(outcome == SignInFailureOutcome.LockedNow
                ? SignInFailureReason.LockedOut
                : SignInFailureReason.InvalidCredentials);
        }

        if (!effective.HasBranchAccess)
        {
            await FailAsync(user, branchId, deviceId, "no_store_access", ct);
            throw new SignInFailedException(SignInFailureReason.NoAccessToStore);
        }

        var wasLocked = user.IsLocked;
        await unitOfWork.ExecuteAsync(async c =>
        {
            user.RecordSuccessfulSignIn(clock.UtcNow);
            if (check == CredentialCheck.SuccessRehashNeeded)
            {
                var newHash = hasher.Hash(secret!);
                user.UpgradeHashes(usePassword ? null : newHash, usePassword ? newHash : null);
            }

            if (wasLocked)
            {
                await auditLog.AppendAsync(new AuditEntry(
                    "user.unlocked", "user", user.Id, user.TenantId, branchId, deviceId, user.Id,
                    NewValues: AuditJson.Of(new { method = "owner_password" })), c);
            }
        }, ct);

        return effective;
    }

    private Task FailAsync(User user, Guid branchId, Guid deviceId, string reason, CancellationToken ct, bool lockedNow = false) =>
        unitOfWork.ExecuteAsync(async c =>
        {
            await auditLog.AppendAsync(new AuditEntry(
                "session.sign_in_failed", "user", user.Id, user.TenantId, branchId, deviceId, user.Id,
                NewValues: AuditJson.Of(new { reason, failedAttempts = user.FailedAttempts })), c);
            if (lockedNow)
            {
                await auditLog.AppendAsync(new AuditEntry(
                    "user.locked_out", "user", user.Id, user.TenantId, branchId, deviceId, user.Id), c);
            }
        }, ct);

    private async Task<User?> FindAsync(Guid tenantId, string username, CancellationToken ct)
    {
        try
        {
            return await users.GetByUsernameAsync(tenantId, User.NormalizeUsername(username), ct);
        }
        catch (DomainException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} signed in")]
    private static partial void LogSignedIn(ILogger logger, Guid userId);
}
