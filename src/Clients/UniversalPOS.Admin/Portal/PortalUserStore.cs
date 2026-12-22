using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>
/// Identity user store that keeps the authenticator (TOTP) secret encrypted in the database (SECURITY.md: MFA secrets
/// are never stored readable). Encrypted with ASP.NET Core Data Protection, whose keys live outside the database
/// (the portal's keys volume), so a database copy alone can't produce sign-in codes.
/// If the keys are ever lost, each owner sets the authenticator up again (admin portal-user reset).
/// </summary>
public sealed class PortalUserStore(PortalIdentityDbContext db, IDataProtectionProvider protection, IdentityErrorDescriber? describer = null)
    : UserStore<PortalUser, IdentityRole<Guid>, PortalIdentityDbContext, Guid>(db, describer)
{
    private const string Provider = "[AspNetUserStore]";
    private const string KeyName = "AuthenticatorKey";
    private readonly IDataProtector _protector = protection.CreateProtector("TindahanMate.Portal.AuthenticatorKey.v1");

    public override Task SetTokenAsync(PortalUser user, string loginProvider, string name, string? value, CancellationToken cancellationToken)
        => base.SetTokenAsync(user, loginProvider, name, IsKey(loginProvider, name) && value is not null ? _protector.Protect(value) : value,
            cancellationToken);

    public override async Task<string?> GetTokenAsync(PortalUser user, string loginProvider, string name, CancellationToken cancellationToken)
    {
        var value = await base.GetTokenAsync(user, loginProvider, name, cancellationToken);
        if (!IsKey(loginProvider, name) || value is null)
        {
            return value;
        }

        try
        {
            return _protector.Unprotect(value);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null; // keys lost or value tampered with: treated as "no authenticator", so sign-in by code fails safely
        }
    }

    private static bool IsKey(string loginProvider, string name) => loginProvider == Provider && name == KeyName;
}
