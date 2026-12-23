using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Serilog;
using UniversalPOS.Application;
using UniversalPOS.Infrastructure.Postgres;
using UniversalPOS.Infrastructure.Postgres.Provider;
using UniversalPOS.Provider.Components;
using UniversalPOS.Provider.Portal;
using UniversalPOS.Web;

Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();
var isAdmin = args is ["admin", ..];

try
{
    var builder = WebApplication.CreateBuilder(isAdmin ? [] : args);
    builder.Services.AddSerilog((services, lc) => lc
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteToFiles(builder.Configuration, "provider")
        .WriteTo.Console());

    // Two logins (deployment/cloud/db-roles.sql): tm_provider can't read any client's records; tm_visit reads one client's
    // reports, and only while that client's owner allows it.
    builder.Services.AddUniversalPosProviderApplication();
    builder.Services.AddUniversalPosProviderData(Required("Provider"));
    if (!isAdmin)
    {
        builder.Services.AddUniversalPosVisitData(Required("Visit"));
    }

    builder.Services.AddIdentityCore<ProviderUser>(o =>
        {
            o.Password.RequiredLength = 14;
            o.Password.RequireDigit = false;
            o.Password.RequireLowercase = false;
            o.Password.RequireUppercase = false;
            o.Password.RequireNonAlphanumeric = false;
            o.Lockout.MaxFailedAccessAttempts = 5;
            o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            o.Lockout.AllowedForNewUsers = true;
            o.User.RequireUniqueEmail = true;
        })
        .AddEntityFrameworkStores<ProviderDbContext>()
        .AddUserStore<ProviderUserStore>()
        .AddSignInManager()
        .AddClaimsPrincipalFactory<ProviderClaimsFactory>()
        .AddDefaultTokenProviders();
    builder.Services.Configure<SecurityStampValidatorOptions>(o =>
    {
        o.ValidationInterval = TimeSpan.FromMinutes(1); // a reset or switched-off account is out at once
        o.OnRefreshingPrincipal = ProviderClaims.KeepSignInMethodAsync;
    });

    // The browser reaches this site through the encrypted SSH connection, at http://localhost: no cookie leaves the computer
    // outside it.
    var minutes = Math.Clamp(builder.Configuration.GetValue("Provider:SessionMinutes", 30), 5, 120);
    builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies(c =>
    {
        c.ApplicationCookie?.Configure(o =>
        {
            Protect(o.Cookie, "tm_provider");
            o.ExpireTimeSpan = TimeSpan.FromMinutes(minutes);
            o.SlidingExpiration = true;
            o.LoginPath = "/login";
            o.AccessDeniedPath = "/login";
        });
        c.TwoFactorUserIdCookie?.Configure(o => Protect(o.Cookie, "tm_provider_2fa"));
    });
    builder.Services.AddAuthorizationBuilder()
        .AddPolicy(ProviderClaims.PasswordOnly, p => p.RequireAuthenticatedUser())
        .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireClaim("amr", "mfa").Build());
    builder.Services.AddCascadingAuthenticationState();
    builder.Services.AddScoped<ProviderCodes>();

    var dp = builder.Services.AddDataProtection().SetApplicationName("TindahanMate.Provider");
    if (builder.Configuration["Provider:KeysPath"] is { Length: > 0 } keys)
    {
        dp.PersistKeysToFileSystem(new DirectoryInfo(keys));
    }

    builder.Services.AddRateLimiter(o =>
    {
        o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        var tries = builder.Configuration.GetValue("Provider:SignInPer5Minutes", 20);
        o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
            HttpMethods.IsPost(http.Request.Method) && (http.Request.Path.StartsWithSegments("/login") || http.Request.Path.StartsWithSegments("/setup"))
                ? RateLimitPartition.GetFixedWindowLimiter("in", _ => new FixedWindowRateLimiterOptions { PermitLimit = tries, Window = TimeSpan.FromMinutes(5) })
                : RateLimitPartition.GetNoLimiter("other"));
    });
    builder.Services.AddHealthChecks().AddDbContextCheck<ProviderDbContext>("postgres");
    builder.Services.AddRazorComponents();
    builder.Services.AddAntiforgery(o => Protect(o.Cookie, "tm_provider_form"));

    // The largest form here is a few pages of text; nothing is uploaded.
    builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 1024 * 1024);

    var app = builder.Build();
    if (isAdmin)
    {
        return await ProviderCli.RunAsync(app.Services, args, Console.Out);
    }

    if (!app.Environment.IsDevelopment())
    {
        app.UseExceptionHandler("/error", createScopeForErrors: true);
    }

    app.Use(async (context, next) =>
    {
        var h = context.Response.Headers;
        h.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; style-src 'self'; script-src 'self'; frame-ancestors 'none'; form-action 'self'; base-uri 'self'";
        h.XContentTypeOptions = "nosniff";
        h.XFrameOptions = "DENY";
        h["Referrer-Policy"] = "no-referrer";
        h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        await next();
    });
    app.UsePageProblems();
    app.UseSerilogRequestLogging();
    app.UseRateLimiter();
    app.UseAuthentication();
    app.UseRealNotFound();
    app.UseAuthorization();
    app.UseAntiforgery();
    app.Use(async (context, next) =>
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            context.Response.Headers.CacheControl = "no-store"; // nothing about clients stays in the browser after signing out
        }

        await next();
    });

    app.MapStaticAssets().AllowAnonymous();
    app.MapHealthChecks("/health").AllowAnonymous();
    app.MapPost("/logout", async (HttpContext http, IAntiforgery forms, SignInManager<ProviderUser> signIn) =>
    {
        if (!await forms.IsRequestValidAsync(http))
        {
            return Results.BadRequest();
        }

        await signIn.SignOutAsync();
        return Results.LocalRedirect("/login");
    }).RequireAuthorization(ProviderClaims.PasswordOnly);
    app.MapRazorComponents<App>();

    await app.RunAsync();
    return 0;

    string Required(string name) => builder.Configuration.GetConnectionString(name) is { Length: > 0 } value ? value
        : throw new InvalidOperationException($"ConnectionStrings:{name} is not set (user-secrets or the ConnectionStrings__{name} variable).");

    static void Protect(CookieBuilder cookie, string name)
    {
        cookie.Name = name;
        cookie.HttpOnly = true;
        cookie.SameSite = SameSiteMode.Strict;
        cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    }
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Provider portal terminated unexpectedly");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

/// <summary>Entry point marker for WebApplicationFactory in tests.</summary>
public partial class Program;
