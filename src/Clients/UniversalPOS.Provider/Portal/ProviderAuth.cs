using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Provider;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Provider;
using UniversalPOS.Infrastructure.Postgres.Provider;

namespace UniversalPOS.Provider.Portal;

public static class ProviderClaims
{
    /// <summary>Policy for first setup and signing out: password accepted, no authenticator code yet.</summary>
    public const string PasswordOnly = "password-only";
    public const string Name = "tm_name";

    public static ProviderActor Actor(this ClaimsPrincipal user) => new(
        Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("Not signed in.")),
        user.FindFirstValue(Name) ?? "Provider");

    /// <summary>Carries "signed in with the code" over when the session is renewed from the database (as on the owner portal).</summary>
    public static Task KeepSignInMethodAsync(SecurityStampRefreshingPrincipalContext context)
    {
        if (context.NewPrincipal?.Identity is ClaimsIdentity fresh && context.CurrentPrincipal is { } current)
        {
            fresh.AddClaims(current.FindAll("amr").Where(c => !fresh.HasClaim(c.Type, c.Value)).Select(c => new Claim(c.Type, c.Value)).ToList());
        }

        return Task.CompletedTask;
    }
}

public sealed class ProviderClaimsFactory(UserManager<ProviderUser> users, IOptions<IdentityOptions> options) : UserClaimsPrincipalFactory<ProviderUser>(users, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ProviderUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(ProviderClaims.Name, string.IsNullOrWhiteSpace(user.DisplayName) ? "Provider" : user.DisplayName));
        return identity;
    }
}

/// <summary>Keeps the authenticator secret encrypted, with keys outside the database (as <c>PortalUserStore</c> does for owners).</summary>
public sealed class ProviderUserStore(ProviderDbContext db, IDataProtectionProvider protection, IdentityErrorDescriber? describer = null)
    : UserOnlyStore<ProviderUser, ProviderDbContext, Guid>(db, describer)
{
    private const string Provider = "[AspNetUserStore]";
    private const string KeyName = "AuthenticatorKey";
    private readonly IDataProtector _protector = protection.CreateProtector("TindahanMate.Provider.AuthenticatorKey.v1");

    public override Task SetTokenAsync(ProviderUser user, string loginProvider, string name, string? value, CancellationToken cancellationToken) =>
        base.SetTokenAsync(user, loginProvider, name, IsKey(loginProvider, name) && value is not null ? _protector.Protect(value) : value, cancellationToken);

    public override async Task<string?> GetTokenAsync(ProviderUser user, string loginProvider, string name, CancellationToken cancellationToken)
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
            return null; // keys lost: no code is right until the server command resets the sign-in
        }
    }

    private static bool IsKey(string loginProvider, string name) => loginProvider == Provider && name == KeyName;
}

/// <summary>
/// Checks authenticator codes, at sign-in and again before a risky change. A code works once, and wrong ones count towards the
/// lock (5 tries, 15 minutes), so a session left open can't be used to guess.
/// </summary>
public sealed class ProviderCodes(UserManager<ProviderUser> users, ProviderDbContext db, IProviderStore store, IClock clock)
{
    private static readonly TimeSpan Life = TimeSpan.FromMinutes(3); // Identity accepts the codes of 90 seconds before and after

    /// <returns>Null when the code is right, otherwise what to tell the person.</returns>
    public async Task<string?> CheckAsync(ProviderUser user, string? typed)
    {
        ArgumentNullException.ThrowIfNull(user);
        const string locked = "Too many wrong codes. Wait 15 minutes.";
        if (await users.IsLockedOutAsync(user))
        {
            return locked;
        }

        var code = new string((typed ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        if (code.Length == 6 && await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, code))
        {
            var (hash, now) = (CloudSecrets.Hash($"{user.Id}|{code}"), clock.UtcNow);
            var since = now - Life;
            // One statement, so the same code sent twice at once is still accepted once.
            var first = await db.Users.Where(u => u.Id == user.Id && (u.LastCodeHash != hash || u.LastCodeAt == null || u.LastCodeAt < since))
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.LastCodeHash, hash).SetProperty(x => x.LastCodeAt, now));
            if (first == 0)
            {
                return "That code was just used. Wait for the next one in your app.";
            }

            (user.LastCodeHash, user.LastCodeAt) = (hash, now); // the row in memory is saved by Identity next
            await users.ResetAccessFailedCountAsync(user);
            return null;
        }

        await users.AccessFailedAsync(user);
        var isLocked = await users.IsLockedOutAsync(user);
        await store.AuditAsync(null, user.Id, isLocked ? "provider.locked_out" : "provider.code_failed", "- wrong authenticator code");
        return isLocked ? locked : "That code is not right. Codes change every 30 seconds.";
    }

    /// <summary>The same for the signed-in person, before a risky change.</summary>
    public async Task<string?> CheckAsync(ClaimsPrincipal principal, string? typed) =>
        await users.GetUserAsync(principal) is { } user ? await CheckAsync(user, typed) : "Sign in again.";
}
