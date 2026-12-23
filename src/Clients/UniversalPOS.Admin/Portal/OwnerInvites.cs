using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Devices;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>
/// One-time links for owners (docs/SPRINT-16.md): the first sign-in of a client the provider added, and a new sign-in for an
/// owner who lost theirs. The owner chooses the password here; the provider never sees it. Opening the page changes nothing
/// (mail programs open links by themselves); the link is used up when the password is saved.
/// </summary>
public sealed partial class OwnerInviteService(
    PortalIdentityDbContext db,
    UserManager<PortalUser> users,
    IAccountStore accounts,
    ITenantScope scope,
    IMailSender mail,
    SmtpOptions smtp,
    IPortalAuditLog audit,
    IClock clock,
    IConfiguration configuration,
    ILogger<OwnerInviteService> logger)
{
    public async Task<PortalOwnerInvite?> FindAsync(string? code, CancellationToken cancellationToken = default)
    {
        if (code is not { Length: >= 40 and <= 100 })
        {
            return null;
        }

        var (hash, now) = (CloudSecrets.Hash(code), clock.UtcNow);
        var invite = await db.OwnerInvites.AsNoTracking().FirstOrDefaultAsync(i => i.CodeHash == hash && i.ClosedAt == null && i.ExpiresAt > now, cancellationToken);
        if (invite is null)
        {
            return null;
        }

        scope.EnterAccount(invite.AccountId);
        var account = await accounts.GetAsync(invite.AccountId, cancellationToken);
        // The provider has seen a link that wasn't emailed. Once the client has records, it must not open them.
        return account is null || (!invite.ByEmail && account.TenantId is not null) ? null : invite;
    }

    /// <summary>Saves the owner's password and uses the link up. Null with a reason when it didn't work.</summary>
    public async Task<(PortalUser? User, string? Problem)> AcceptAsync(string? code, string password, CancellationToken cancellationToken = default)
    {
        const string gone = "This link was already used or has ended. Ask for a new one.";
        if (await FindAsync(code, cancellationToken) is not { } invite)
        {
            return (null, gone);
        }

        var tenant = (await accounts.GetAsync(invite.AccountId, cancellationToken))?.TenantId;
        var now = clock.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        // Two at the same moment: only one gets the row.
        if (await db.OwnerInvites.Where(i => i.Id == invite.Id && i.ClosedAt == null).ExecuteUpdateAsync(u => u.SetProperty(i => i.ClosedAt, now), cancellationToken) == 0)
        {
            return (null, gone);
        }

        PortalUser? user;
        IdentityResult result;
        if (invite.UserId is { } id)
        {
            user = await users.FindByIdAsync(id.ToString());
            if (user is null)
            {
                return (null, gone);
            }

            result = await OwnerSignIn.ResetAsync(users, user, password, chooseOwn: false);
        }
        else
        {
            user = new PortalUser
            {
                Id = Guid.CreateVersion7(), UserName = invite.Email, Email = invite.Email, EmailConfirmed = invite.ByEmail, DisplayName = invite.DisplayName,
                AccountId = invite.AccountId, TenantId = tenant, MustFinishSetup = true, MustChoosePassword = false, TermsVersion = PortalLegal.Version,
                TermsAcceptedAt = now, CreatedAt = now, LockoutEnabled = true,
            };
            result = await users.CreateAsync(user, password);
        }

        if (!result.Succeeded)
        {
            return (null, string.Join(" ", result.Errors.Select(e => e.Description))); // rolled back: the link still works
        }

        await tx.CommitAsync(cancellationToken);
        await audit.WriteAsync(user.TenantId, user.Id, invite.UserId is null ? "portal.invite_accepted" : "portal.sign_in_reset", null, cancellationToken);
        return (user, null);
    }

    /// <summary>Makes and emails the links the provider asked for. Only here is the code known, and only the owner's address gets it.</summary>
    public async Task SendWaitingAsync(CancellationToken cancellationToken = default)
    {
        if (!smtp.IsConfigured)
        {
            return;
        }

        var now = clock.UtcNow;
        foreach (var invite in await db.OwnerInvites.Where(i => i.ByEmail && i.CodeHash == null && i.ClosedAt == null && i.ExpiresAt > now)
                     .OrderBy(i => i.CreatedAt).Take(20).ToListAsync(cancellationToken))
        {
            var code = CloudSecrets.NewToken();
            invite.CodeHash = CloudSecrets.Hash(code);
            await db.SaveChangesAsync(cancellationToken);
            try
            {
                await mail.SendAsync(Compose(invite, new Uri(BaseAddress, "welcome?code=" + code)), cancellationToken);
                invite.SentAt = clock.UtcNow;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                LogNotSent(logger, ex.GetType().Name); // the type only: a mail server's answer can repeat the address
                invite.CodeHash = null; // tried again next time, with another code
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private Uri BaseAddress => new(configuration["Portal:PublicUrl"] is { Length: > 0 } url ? url : "https://pos.fourseventechnology.com/");

    private static PortalMail Compose(PortalOwnerInvite invite, Uri link) => invite.UserId is null
        ? new("owner invitation", invite.Email, "Your TindahanMate sign-in", $"""
            Your TindahanMate POS account is ready. Choose your own password and set up your authenticator app here:

            {link}

            The link works once, for 3 days. Nobody from TindahanMate will ever ask you for your password or codes.
            """)
        : new("owner reset", invite.Email, "Set up your TindahanMate sign-in again", $"""
            Your provider was asked to reset your sign-in for TindahanMate POS. Choose a new password and set up your authenticator app here:

            {link}

            The link works once, for 3 days. Until you use it, your old password keeps working. If you didn't ask for this, don't open the link and tell us.
            """);

    [LoggerMessage(Level = LogLevel.Error, Message = "An owner's link was not emailed ({Error}). Check Portal:Smtp and the mailbox; it is tried again.")]
    private static partial void LogNotSent(ILogger logger, string error);
}

/// <summary>Looks every minute whether an owner waits for a link.</summary>
public sealed partial class OwnerInviteMailer(IServiceScopeFactory scopes, SmtpOptions smtp, ILogger<OwnerInviteMailer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!smtp.IsConfigured)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<OwnerInviteService>().SendWaitingAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Looking for owner links to email failed; it is tried again in a minute")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}

internal static class OwnerSignIn
{
    /// <summary>
    /// A new password, authenticator set up again, Google unlinked, lock removed, and every open session signed out.
    /// </summary>
    /// <param name="chooseOwn">The password is a temporary one: first setup asks for their own.</param>
    public static async Task<IdentityResult> ResetAsync(UserManager<PortalUser> users, PortalUser user, string password, bool chooseOwn)
    {
        foreach (var validator in users.PasswordValidators)
        {
            if (await validator.ValidateAsync(users, user, password) is { Succeeded: false } refused)
            {
                return refused;
            }
        }

        await users.RemovePasswordAsync(user);
        await users.AddPasswordAsync(user, password);
        await users.SetTwoFactorEnabledAsync(user, false);
        await users.ResetAuthenticatorKeyAsync(user);
        foreach (var login in await users.GetLoginsAsync(user))
        {
            await users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey); // Google is linked again at the next Google sign-in
        }

        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        user.MustFinishSetup = true;
        user.MustChoosePassword = chooseOwn;
        await users.UpdateAsync(user);
        return await users.UpdateSecurityStampAsync(user);
    }
}
