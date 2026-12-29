using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>What owners change about themselves on the Profile page (docs/SPRINT-27.md). Call only from a session signed in with the code; it stays open.</summary>
public sealed class OwnerProfileService(SignInManager<PortalUser> signIn, IPortalAuditLog audit, MailQueue mails)
{
    private UserManager<PortalUser> Users => signIn.UserManager;

    public async Task RenameAsync(PortalUser user, string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(name);
        user.DisplayName = name.Trim();
        (await Users.UpdateAsync(user)).ThrowIfFailed();
        await SignInAgainAsync(user); // the name is in the cookie
        await audit.WriteAsync(user.TenantId, user.Id, "portal.name_changed", null, cancellationToken);
    }

    /// <summary>
    /// Needs the present password, and wrong ones count as at sign-in: an open page must not become a way to guess it. The new password
    /// ends every remembered device, and other open sessions at their next check (within 30 minutes). Null when it worked, otherwise what to tell the owner.
    /// </summary>
    public async Task<string?> ChangePasswordAsync(PortalUser user, string current, string password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (await Users.IsLockedOutAsync(user))
        {
            return TooMany;
        }

        if (!await Users.CheckPasswordAsync(user, current))
        {
            await Users.AccessFailedAsync(user);
            await audit.WriteAsync(user.TenantId, user.Id, "portal.password_change_refused", "wrong present password", cancellationToken);
            return await Users.IsLockedOutAsync(user) ? TooMany : "The present password is not right.";
        }

        var result = await Users.ChangePasswordAsync(user, current, password);
        if (!result.Succeeded)
        {
            return string.Join(" ", result.Errors.Select(e => e.Description));
        }

        await Users.ResetAccessFailedCountAsync(user);
        await SignInAgainAsync(user);
        await audit.WriteAsync(user.TenantId, user.Id, "portal.password_changed", "profile page", cancellationToken);
        mails.Enqueue(new PortalMail("password changed", user.Email!, "Your TindahanMate password was changed", """
            The password of your TindahanMate POS owner portal was just changed on the Profile page.

            If this wasn't you, write to possupport@fourseventechnology.com at once.
            """));
        return null;
    }

    private const string TooMany = "Too many wrong passwords. Try again in 15 minutes.";

    private Task SignInAgainAsync(PortalUser user) => signIn.SignInWithClaimsAsync(user, isPersistent: false, [new Claim("amr", "mfa")]);
}
