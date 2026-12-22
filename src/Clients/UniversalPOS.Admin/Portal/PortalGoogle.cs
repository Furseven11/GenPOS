using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Identity;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>
/// Optional "Sign in with Google" for the owner's EXISTING portal account. Signing in never creates an account (that is
/// <see cref="SignUpService"/>, on its own page and with the terms accepted), and never replaces the
/// authenticator code: after Google the owner still types the 6-digit code (2FA).
/// Off unless Portal:Google:ClientId and Portal:Google:ClientSecret are set (server .env, never the repo).
/// Google only accepts HTTPS return addresses on a real domain (or localhost), so on the LAN address it can't work
/// before Step 4; see deployment/cloud/README.md.
/// </summary>
public static class PortalGoogle
{
    public const string Scheme = GoogleDefaults.AuthenticationScheme;
    public const string VerifiedClaim = "email_verified";

    public static bool IsConfigured(IConfiguration config) =>
        !string.IsNullOrWhiteSpace(config["Portal:Google:ClientId"]) && !string.IsNullOrWhiteSpace(config["Portal:Google:ClientSecret"]);

    public static void AddPortalGoogle(this AuthenticationBuilder auth, IConfiguration config, bool requireHttps)
    {
        auth.AddGoogle(Scheme, o =>
        {
            o.ClientId = config["Portal:Google:ClientId"]!;
            o.ClientSecret = config["Portal:Google:ClientSecret"]!;
            o.SignInScheme = IdentityConstants.ExternalScheme;
            o.CallbackPath = "/signin-google";
            o.Scope.Clear();
            o.Scope.Add("openid");
            o.Scope.Add("email"); // only the email, to match the owner's account (data minimisation)
            o.ClaimActions.MapJsonKey(VerifiedClaim, VerifiedClaim);
            o.SaveTokens = false; // Google's tokens are not kept: we only need to know who signed in
            o.UsePkce = true;
            // Google returns with a top-level GET from another site: Lax lets the browser send this cookie back.
            o.CorrelationCookie.SameSite = SameSiteMode.Lax;
            o.CorrelationCookie.HttpOnly = true;
            o.CorrelationCookie.SecurePolicy = requireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            o.AccessDeniedPath = "/login?google=cancelled";
            o.Events.OnRedirectToAuthorizationEndpoint = c =>
            {
                c.Response.Redirect(c.RedirectUri + "&prompt=select_account");
                return Task.CompletedTask;
            };
            o.Events.OnRemoteFailure = c =>
            {
                c.HandleResponse();
                c.Response.Redirect("/login?google=failed");
                return Task.CompletedTask;
            };
        });
    }

    /// <summary>POST /login/google and /signup/google (with the page's antiforgery token): send the owner to Google.</summary>
    public static void MapPortalGoogle(this IEndpointRouteBuilder app)
    {
        Map(app, "/login/google", "/login", form => "/login/google/done?returnUrl=" + Uri.EscapeDataString(Components.Pages.Account.Login.Safe(form["returnUrl"])));
        Map(app, "/signup/google", "/signup", _ => "/signup/google/done");
    }

    private static void Map(IEndpointRouteBuilder app, string path, string page, Func<IFormCollection, string> doneAt) =>
        app.MapPost(path, async (HttpContext http, IAntiforgery antiforgery, SignInManager<PortalUser> signIn) =>
        {
            if (!await antiforgery.IsRequestValidAsync(http))
            {
                return Results.LocalRedirect(page);
            }

            var back = doneAt(await http.Request.ReadFormAsync());
            await http.SignOutAsync(IdentityConstants.ExternalScheme);
            return Results.Challenge(signIn.ConfigureExternalAuthenticationProperties(Scheme, back), [Scheme]);
        }).AllowAnonymous().DisableAntiforgery(); // checked by hand above (the endpoint reads no bound form model)

    /// <summary>The address, only when Google itself checked it.</summary>
    public static string? VerifiedEmail(ExternalLoginInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return info.Principal.FindFirstValue(ClaimTypes.Email)?.Trim() is { Length: > 0 } email
               && string.Equals(info.Principal.FindFirstValue(VerifiedClaim), "true", StringComparison.OrdinalIgnoreCase) ? email : null;
    }

    /// <summary>
    /// Finds the owner's account for a Google sign-in. A Google account already linked is used as it is. Otherwise the
    /// Google email must be verified and belong to a portal account that has finished setup (authenticator on); that
    /// Google account is then linked, so a later change of the Google email can't move it to another account.
    /// </summary>
    public static async Task<GoogleMatch> MatchAsync(UserManager<PortalUser> users, IPortalAuditLog audit, ExternalLoginInfo info)
    {
        var linked = await users.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
        if (linked is not null)
        {
            return linked is { MustFinishSetup: false, TwoFactorEnabled: true } ? new(GoogleOutcome.Ok, linked)
                // Signed up with this Google account and left before the authenticator was set up: go on there.
                : linked is { MustFinishSetup: true, TwoFactorEnabled: false, MustChoosePassword: false } ? new(GoogleOutcome.ContinueSetup, linked)
                : new(GoogleOutcome.SetupNotFinished, linked);
        }

        if (VerifiedEmail(info) is not { } email)
        {
            await audit.WriteAsync(null, null, "portal.google_refused", "email not verified by Google");
            return new(GoogleOutcome.EmailNotVerified, null);
        }

        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            await audit.WriteAsync(null, null, "portal.google_refused", "no portal account for " + email);
            return new(GoogleOutcome.NoAccount, null);
        }

        if (user.MustFinishSetup || !user.TwoFactorEnabled)
        {
            return new(GoogleOutcome.SetupNotFinished, user);
        }

        if ((await users.GetLoginsAsync(user)).Any(l => l.LoginProvider == info.LoginProvider))
        {
            await audit.WriteAsync(user.TenantId, user.Id, "portal.google_refused", "another Google account is linked");
            return new(GoogleOutcome.OtherGoogleLinked, user);
        }

        var added = await users.AddLoginAsync(user, new UserLoginInfo(info.LoginProvider, info.ProviderKey, "Google"));
        if (!added.Succeeded)
        {
            return new(GoogleOutcome.OtherGoogleLinked, user);
        }

        await audit.WriteAsync(user.TenantId, user.Id, "portal.google_linked", email);
        return new(GoogleOutcome.Ok, user);
    }
}

/// <summary>Which optional sign-in methods this server has switched on.</summary>
public sealed record PortalFeatures(bool Google);

public enum GoogleOutcome
{
    Ok,
    EmailNotVerified,
    NoAccount,
    SetupNotFinished,
    ContinueSetup,
    OtherGoogleLinked,
}

public sealed record GoogleMatch(GoogleOutcome Outcome, PortalUser? User);
