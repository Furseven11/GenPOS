using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using UniversalPOS.Application.Portal;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Admin.Portal;

public static class PortalClaims
{
    public const string Tenant = "tm_tenant";

    /// <summary>The account of an owner who signed up.</summary>
    public const string Account = "tm_account";

    /// <summary>Policy for everything except sign-in and first setup: signed in WITH the authenticator code.</summary>
    public const string SignedInWithCode = "signed-in-with-code";

    /// <summary>Policy for the first-setup page: password accepted, authenticator not set up yet.</summary>
    public const string PasswordOnly = "password-only";

    /// <summary>The signed-in user and their business, from the cookie (never from the request).</summary>
    public static PortalActor Actor(this ClaimsPrincipal user) => new(
        Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("Not signed in.")),
        Guid.Parse(user.FindFirstValue(Tenant) ?? throw new InvalidOperationException("No business on this account.")));

    /// <summary>The account of a signed-up owner whose first device isn't linked yet, or null.</summary>
    public static Guid? AccountWithoutBusiness(this ClaimsPrincipal user) =>
        user.FindFirst(Tenant) is null && Guid.TryParse(user.FindFirstValue(Account), out var id) ? id : null;

    /// <summary>ASP.NET Core Identity adds amr=mfa only after a successful authenticator-code sign-in.</summary>
    public static bool HasCode(this ClaimsPrincipal user) => user.HasClaim("amr", "mfa");

    /// <summary>
    /// Identity rebuilds the session from the database every 30 minutes and drops how the user signed in (amr).
    /// Carry it over, so a session signed in with the code stays one. Runs only after the security stamp matched.
    /// </summary>
    public static Task KeepSignInMethodAsync(SecurityStampRefreshingPrincipalContext context)
    {
        if (context.NewPrincipal?.Identity is ClaimsIdentity fresh && context.CurrentPrincipal is { } current)
        {
            fresh.AddClaims(current.FindAll("amr").Where(c => !fresh.HasClaim(c.Type, c.Value)).Select(c => new Claim(c.Type, c.Value)).ToList());
        }

        return Task.CompletedTask;
    }
}

/// <summary>Adds the business (tenant) and display name to the cookie when a user signs in.</summary>
public sealed class PortalClaimsFactory(UserManager<PortalUser> users, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<PortalUser>(users, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(PortalUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        if (user.TenantId is { } tenant)
        {
            identity.AddClaim(new Claim(PortalClaims.Tenant, tenant.ToString()));
        }

        if (user.AccountId is { } account)
        {
            identity.AddClaim(new Claim(PortalClaims.Account, account.ToString()));
        }

        identity.AddClaim(new Claim("tm_name", string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email ?? "Owner" : user.DisplayName));
        return identity;
    }
}
