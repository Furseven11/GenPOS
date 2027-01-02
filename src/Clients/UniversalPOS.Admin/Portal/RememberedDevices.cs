using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>A browser where the owner ticked "Remember this device".</summary>
public sealed record RememberedDevice(string Id, string Name, DateTimeOffset AddedAt, DateTimeOffset UsedAt, DateTimeOffset EndsAt, bool IsThis);

/// <summary>
/// "Remember this device" (docs/SPRINT-26.md): the authenticator code isn't asked again in a browser where the owner typed it and ticked
/// the box. The password always is. The cookie holds a random secret; the server keeps only its hash, among the owner's Identity tokens,
/// so each device can be removed. The end date is fixed when the code is typed and never moves. An entry is tied to the account's
/// security stamp: a new password, a sign-in reset or a new authenticator ends them all at once.
/// </summary>
public sealed class RememberedDeviceService(
    PortalIdentityDbContext db,
    SignInManager<PortalUser> signIn,
    IPortalAuditLog audit,
    IClock clock,
    IConfiguration configuration)
{
    internal const string Store = "TindahanMate.RememberedDevice";
    private const int MostDevices = 10;

    /// <summary>How long a device is remembered (<c>Portal:RememberDays</c>). A shorter time counts at once, also for devices
    /// remembered before; 0 switches it off.</summary>
    public int Days { get; } = Math.Clamp(configuration.GetValue("Portal:RememberDays", 15), 0, 90);

    private bool Secure { get; } = configuration.GetValue("Portal:RequireHttps", true);

    /// <summary>Call only right after the owner's authenticator code was accepted.</summary>
    public async Task RememberAsync(HttpContext http, PortalUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(user);
        if (Days == 0)
        {
            return;
        }

        var now = clock.UtcNow;
        var entries = await EntriesAsync(user, cancellationToken);
        var old = entries.Where(e => !IsGood(e.Entry, user, now)).Select(e => e.Id)
            .Concat(entries.Where(e => IsGood(e.Entry, user, now)).OrderByDescending(e => e.Entry!.Used).Skip(MostDevices - 1).Select(e => e.Id))
            .Append(IdIn(http, user)) // ticked again in the same browser: the new entry replaces the old one
            .OfType<string>().ToList();
        await Rows(user).Where(t => old.Contains(t.Name)).ExecuteDeleteAsync(cancellationToken);

        var (id, secret) = (Guid.CreateVersion7().ToString("N"), WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32)));
        var entry = new Entry(Hash(secret), Hash(user.SecurityStamp), BrowserName.From(http.Request.Headers.UserAgent), now, now, now.AddDays(Days));
        db.UserTokens.Add(new IdentityUserToken<Guid> { UserId = user.Id, LoginProvider = Store, Name = id, Value = JsonSerializer.Serialize(entry) });
        await db.SaveChangesAsync(cancellationToken);
        http.Response.Cookies.Append(CookieName(user), $"{id}.{secret}", Cookie(entry.Ends));
        await audit.WriteAsync(user.TenantId, user.Id, "portal.device_remembered", entry.Name, cancellationToken);
    }

    /// <summary>
    /// Signs in without the code if this browser is remembered for this owner. Call only for the user of Identity's "password accepted,
    /// code still needed" cookie.
    /// </summary>
    public async Task<bool> TrySignInAsync(HttpContext http, PortalUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(user);
        if (Days == 0 || http.Request.Cookies[CookieName(user)]?.Split('.') is not [var id, var secret])
        {
            return false;
        }

        var now = clock.UtcNow;
        var row = await Rows(user).AsNoTracking().FirstOrDefaultAsync(t => t.Name == id, cancellationToken);
        var entry = Read(row?.Value);
        if (!IsGood(entry, user, now) || !Same(entry!.Secret, Hash(secret)) || !user.TwoFactorEnabled || user.MustFinishSetup
            || await signIn.UserManager.IsLockedOutAsync(user))
        {
            return false;
        }

        // Only if it is still there: a device removed at this moment stays removed.
        var used = JsonSerializer.Serialize(entry with { Used = now });
        if (await Rows(user).Where(t => t.Name == id).ExecuteUpdateAsync(t => t.SetProperty(x => x.Value, used), cancellationToken) == 0)
        {
            return false;
        }

        await signIn.UserManager.ResetAccessFailedCountAsync(user);
        await SignInWithCodeAsync(http, user);
        await audit.WriteAsync(user.TenantId, user.Id, "portal.signed_in", "remembered device: " + entry.Name, cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<RememberedDevice>> ListAsync(HttpContext http, PortalUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var (now, here) = (clock.UtcNow, IdIn(http, user));
        return Days == 0 ? [] : (await EntriesAsync(user, cancellationToken)).Where(e => IsGood(e.Entry, user, now)).OrderByDescending(e => e.Entry!.Used)
            .Select(e => new RememberedDevice(e.Id, e.Entry!.Name, e.Entry.Added, e.Entry.Used, EndOf(e.Entry), e.Id == here)).ToList();
    }

    /// <summary>The code is asked there at the next sign-in. A session that is open there goes on; see <see cref="SignOutOthersAsync"/>.</summary>
    public async Task<bool> RemoveAsync(HttpContext http, PortalUser user, string? id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (string.IsNullOrEmpty(id) || await Rows(user).Where(t => t.Name == id).ExecuteDeleteAsync(cancellationToken) == 0)
        {
            return false;
        }

        if (id == IdIn(http, user))
        {
            http.Response.Cookies.Delete(CookieName(user), Cookie(null));
        }

        await audit.WriteAsync(user.TenantId, user.Id, "portal.device_forgotten", null, cancellationToken);
        return true;
    }

    /// <summary>
    /// For a lost or stolen device: every remembered device is forgotten, and every other open session ends at its next check
    /// (within 30 minutes). Call only from a session signed in with the code; that session stays.
    /// </summary>
    public async Task SignOutOthersAsync(HttpContext http, PortalUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(user);
        (await signIn.UserManager.UpdateSecurityStampAsync(user)).ThrowIfFailed();
        await Rows(user).ExecuteDeleteAsync(cancellationToken);
        http.Response.Cookies.Delete(CookieName(user), Cookie(null));
        await SignInWithCodeAsync(http, user);
        await audit.WriteAsync(user.TenantId, user.Id, "portal.signed_out_everywhere", null, cancellationToken);
    }

    private async Task SignInWithCodeAsync(HttpContext http, PortalUser user)
    {
        await http.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
        await signIn.SignInWithClaimsAsync(user, isPersistent: false, [new Claim("amr", "mfa")]);
    }

    private IQueryable<IdentityUserToken<Guid>> Rows(PortalUser user) => db.UserTokens.Where(t => t.UserId == user.Id && t.LoginProvider == Store);

    private async Task<List<(string Id, Entry? Entry)>> EntriesAsync(PortalUser user, CancellationToken cancellationToken) =>
        (await Rows(user).AsNoTracking().ToListAsync(cancellationToken)).Select(t => (t.Name, Read(t.Value))).ToList();

    /// <summary>Never later than what the setting allows now, so making it shorter also reaches the devices remembered before.</summary>
    private DateTimeOffset EndOf(Entry entry) => entry.Added.AddDays(Days) is var end && end < entry.Ends ? end : entry.Ends;

    private bool IsGood(Entry? entry, PortalUser user, DateTimeOffset now) =>
        entry is not null && EndOf(entry) > now && Same(entry.Stamp, Hash(user.SecurityStamp));

    private static Entry? Read(string? value) => value is null ? null : JsonSerializer.Deserialize<Entry>(value);

    private static bool Same(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static string Hash(string? value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value ?? string.Empty)));

    /// <summary>One per owner, so two owners can share a computer.</summary>
    private string CookieName(PortalUser user) => PortalCookies.Name("tm_portal_device_" + user.Id.ToString("N"), Secure);

    private string? IdIn(HttpContext http, PortalUser user) => http.Request.Cookies[CookieName(user)]?.Split('.')[0];

    private CookieOptions Cookie(DateTimeOffset? ends) =>
        new() { HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = Secure, Path = "/", Expires = ends };

    private sealed record Entry(string Secret, string Stamp, string Name, DateTimeOffset Added, DateTimeOffset Used, DateTimeOffset Ends);
}

internal static class IdentityResults
{
    public static void ThrowIfFailed(this IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Code)));
        }
    }
}

/// <summary>"Chrome on Windows" from what the browser says about itself. Fixed words only, for the owner to tell devices apart.</summary>
public static class BrowserName
{
    // The first match wins: Edge and Opera also say Chrome, Chrome also says Safari, Android also says Linux.
    private static readonly (string Sign, string Name)[] Browsers =
        [("Edg", "Edge"), ("OPR/", "Opera"), ("SamsungBrowser", "Samsung Internet"), ("Firefox", "Firefox"), ("FxiOS", "Firefox"), ("CriOS", "Chrome"), ("Chrome", "Chrome"), ("Safari", "Safari")];

    private static readonly (string Sign, string Name)[] Systems =
        [("iPhone", "iPhone"), ("iPad", "iPad"), ("Android", "Android"), ("Windows", "Windows"), ("Macintosh", "Mac"), ("Linux", "Linux")];

    public static string From(string? userAgent) => $"{Find(Browsers, userAgent) ?? "A browser"} on {Find(Systems, userAgent) ?? "an unknown device"}";

    private static string? Find((string Sign, string Name)[] list, string? text) =>
        list.FirstOrDefault(x => text?.Contains(x.Sign, StringComparison.Ordinal) == true).Name;
}
