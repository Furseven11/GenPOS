using System.Security.Cryptography;
using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Identity;

/// <summary>What the screens need to show the fingerprint button. <see cref="UserId"/> is null while nobody turned it on here.</summary>
public sealed record FingerprintState(FingerprintSupport Support, Guid? UserId, string? DisplayName)
{
    public static FingerprintState None { get; } = new(FingerprintSupport.NotSupported, null, null);

    public bool IsSupported => Support != FingerprintSupport.NotSupported;

    public bool IsOnFor(Guid? userId) => UserId is { } id && id == userId;
}

/// <summary>
/// Fingerprint instead of the PIN on this device, for one user (docs/SECURITY.md §3). The user turns it on after typing
/// their PIN. What the finger opens is the user's id and a digest of their PIN hash, so it stops working when the PIN
/// is changed or reset anywhere. Lockout, disabled users and store access are checked exactly as with a PIN.
/// It never replaces the PIN for a manager's approval.
/// </summary>
public sealed class FingerprintHandler(
    IFingerprintVault vault,
    SignInHandler signIn,
    ICurrentSession session,
    IAuthorizationService authorization,
    IUserRepository users,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog)
{
    private const int IdLength = 16;

    /// <summary>Needs no session: the sign-in screen reads it.</summary>
    public async Task<FingerprintState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        var support = vault.GetSupport();
        if (support == FingerprintSupport.NotSupported)
        {
            return FingerprintState.None;
        }

        var user = await vault.GetUserIdAsync(cancellationToken) is { } id ? await users.GetAsync(id, cancellationToken) : null;
        return new FingerprintState(support, user?.Id, user?.DisplayName);
    }

    /// <summary>Turns it on for the signed-in user, in place of whoever had it here. False when the user closed the window.</summary>
    public async Task<bool> TurnOnAsync(string pin, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        switch (vault.GetSupport())
        {
            case FingerprintSupport.NotSupported:
                throw new ValidationException("This device has no fingerprint reader the app can use.");
            case FingerprintSupport.NoFingerSaved:
                throw new ValidationException("Save your fingerprint in the phone's own Settings first, then come back.");
        }

        var user = await signIn.ConfirmPinAsync(actor, pin, cancellationToken);
        var replaced = await vault.GetUserIdAsync(cancellationToken);
        try
        {
            await vault.SealAsync(user.Id, SecretOf(user),
                new FingerprintPrompt("Turn on fingerprint", $"Touch the reader to use it for {user.DisplayName}"), cancellationToken);
        }
        catch (FingerprintException ex) when (ex.Failure == FingerprintFailure.Cancelled)
        {
            return false;
        }
        catch (FingerprintException ex)
        {
            throw new ValidationException(MessageFor(ex.Failure), ex);
        }

        // The screen may have locked or the user signed out while the phone's window was open.
        if (session.IsLocked || session.Current?.UserId != user.Id)
        {
            await vault.ClearAsync(cancellationToken);
            throw new NotSignedInException();
        }

        await AuditAsync("user.fingerprint_turned_on", actor,
            new { replacedUserId = replaced == user.Id ? null : replaced }, cancellationToken);
        return true;
    }

    /// <summary>Turns off the signed-in user's own fingerprint; another user's stays.</summary>
    public async Task TurnOffAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        if (await vault.GetUserIdAsync(cancellationToken) != actor.UserId)
        {
            return;
        }

        await vault.ClearAsync(cancellationToken);
        await AuditAsync("user.fingerprint_turned_off", actor, new { }, cancellationToken);
    }

    /// <summary>Signs in the user who turned it on here. Null when they closed the window (to use the PIN).</summary>
    public async Task<SessionInfo?> SignInAsync(CancellationToken cancellationToken = default)
    {
        var user = await OpenAsync("Sign in", cancellationToken);
        return user is null ? null : await signIn.SignInWithFingerprintAsync(user, cancellationToken);
    }

    /// <summary>Unlocks the lock screen for the same user only. False when they closed the window.</summary>
    public async Task<bool> ResumeAsync(CancellationToken cancellationToken = default)
    {
        var user = await OpenAsync("Unlock", cancellationToken);
        if (user is null)
        {
            return false;
        }

        if (session.Current is { } current && current.UserId != user.Id)
        {
            throw new ValidationException($"The fingerprint on this device is for {user.DisplayName}. Use your PIN.");
        }

        await signIn.ResumeWithFingerprintAsync(user, cancellationToken);
        return true;
    }

    /// <summary>Asks for the finger and finds its user, whose PIN must still be the one it was turned on with.</summary>
    private async Task<User?> OpenAsync(string title, CancellationToken cancellationToken)
    {
        byte[] secret;
        try
        {
            secret = await vault.OpenAsync(new FingerprintPrompt(title, "Touch the fingerprint reader"), cancellationToken);
        }
        catch (FingerprintException ex) when (ex.Failure == FingerprintFailure.Cancelled)
        {
            return null;
        }
        catch (FingerprintException ex)
        {
            if (ex.Failure == FingerprintFailure.FingersChanged)
            {
                await vault.ClearAsync(cancellationToken);
            }

            throw new ValidationException(MessageFor(ex.Failure), ex);
        }

        var user = secret.Length > IdLength ? await users.GetAsync(new Guid(secret.AsSpan(0, IdLength)), cancellationToken) : null;
        if (user?.PinHash is null || !CryptographicOperations.FixedTimeEquals(secret, SecretOf(user)))
        {
            await vault.ClearAsync(cancellationToken);
            throw new ValidationException("The PIN was changed since fingerprint was turned on. Sign in with your PIN, then turn it on again.");
        }

        return user;
    }

    private static byte[] SecretOf(User user) =>
        [.. user.Id.ToByteArray(), .. SHA256.HashData(Encoding.UTF8.GetBytes(user.PinHash!))];

    private Task AuditAsync(string action, Actor actor, object values, CancellationToken ct) =>
        unitOfWork.ExecuteAsync(c => auditLog.AppendAsync(new AuditEntry(
            action, "user", actor.UserId, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
            NewValues: AuditJson.Of(values)), c), ct);

    private static string MessageFor(FingerprintFailure failure) => failure switch
    {
        FingerprintFailure.TooManyTries => "Too many tries. Use your PIN.",
        FingerprintFailure.FingersChanged =>
            "The fingerprints saved in this phone changed, so fingerprint was turned off. Sign in with your PIN, then turn it on again.",
        _ => "The fingerprint reader did not work. Use your PIN.",
    };
}
