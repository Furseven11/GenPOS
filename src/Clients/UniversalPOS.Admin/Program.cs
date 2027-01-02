using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;
using Serilog;
using UniversalPOS.Admin.Components;
using UniversalPOS.Admin;
using UniversalPOS.Admin.Portal;
using UniversalPOS.Application;
using UniversalPOS.Application.Devices;
using UniversalPOS.Infrastructure.Postgres;
using UniversalPOS.Infrastructure.Postgres.Portal;
using UniversalPOS.Web;

Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();
var isAdmin = PortalCli.IsAdminCommand(args);

try
{
    var builder = WebApplication.CreateBuilder(isAdmin ? [] : args);
    builder.Services.AddSerilog((services, lc) => lc
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteToFiles(builder.Configuration, "portal")
        .WriteTo.Console());

    // Same database as the Cloud API (ConnectionStrings__Cloud from the environment or user-secrets, never the repo).
    var connectionString = builder.Configuration.GetConnectionString("Cloud");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException("ConnectionStrings:Cloud is not set (user-secrets or the ConnectionStrings__Cloud variable).");
    }

    builder.Services.AddUniversalPosPortalApplication();
    builder.Services.AddUniversalPosPortalData(connectionString);
    builder.Services.AddSingleton(builder.Configuration.GetSection(DeviceTokenOptions.Section).Get<DeviceTokenOptions>() ?? new DeviceTokenOptions());

    // Portal sign-in: ASP.NET Core Identity, password + authenticator app (TOTP), lockout after 5 wrong tries.
    builder.Services.AddIdentityCore<PortalUser>(o =>
        {
            o.Password.RequiredLength = 12;
            o.Password.RequireDigit = false;
            o.Password.RequireLowercase = false;
            o.Password.RequireUppercase = false;
            o.Password.RequireNonAlphanumeric = false;
            o.Lockout.MaxFailedAccessAttempts = 5;
            o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            o.Lockout.AllowedForNewUsers = true;
            o.User.RequireUniqueEmail = true;
        })
        .AddEntityFrameworkStores<PortalIdentityDbContext>()
        .AddUserStore<PortalUserStore>()
        .AddSignInManager()
        .AddClaimsPrincipalFactory<PortalClaimsFactory>()
        .AddDefaultTokenProviders();

    builder.Services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = PasswordResetService.LinkLife);
    builder.Services.Configure<SecurityStampValidatorOptions>(o => o.OnRefreshingPrincipal = PortalClaims.KeepSignInMethodAsync);

    var requireHttps = builder.Configuration.GetValue("Portal:RequireHttps", true);
    var auth = builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme);
    auth.AddIdentityCookies(c =>
    {
        c.ApplicationCookie?.Configure(o =>
        {
            o.Cookie.Name = PortalCookies.Name("tm_portal", requireHttps);
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            // Always Secure in production; plain HTTP only for the LAN test in Steps 2-3 (Portal:RequireHttps=false).
            o.Cookie.SecurePolicy = requireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = TimeSpan.FromHours(builder.Configuration.GetValue("Portal:SessionHours", 8));
            o.SlidingExpiration = true;
            o.LoginPath = "/login";
            o.AccessDeniedPath = "/login";
        });
        c.TwoFactorUserIdCookie?.Configure(o =>
        {
            o.Cookie.Name = PortalCookies.Name("tm_portal_2fa", requireHttps);
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = requireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        });
        // Holds who Google said signed in, for a few minutes, until the account is matched (Lax: Google returns cross-site).
        c.ExternalCookie?.Configure(o =>
        {
            o.Cookie.Name = PortalCookies.Name("tm_portal_ext", requireHttps);
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = requireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = TimeSpan.FromMinutes(5);
        });
    });

    builder.Services.AddAntiforgery(o =>
    {
        o.Cookie.Name = PortalCookies.Name("tm_portal_form", requireHttps);
        o.Cookie.Path = "/";
        o.Cookie.SecurePolicy = requireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
    });

    // Sign-up (Sprint 11): closed by default, and an open one doesn't start without HTTPS, the mailbox and the robot check.
    var smtp = builder.Configuration.GetSection("Portal:Smtp").Get<SmtpOptions>() ?? new SmtpOptions();
    var turnstile = builder.Configuration.GetSection("Portal:Turnstile").Get<TurnstileOptions>() ?? new TurnstileOptions();
    builder.Services.AddSingleton(smtp);
    builder.Services.AddSingleton(turnstile);
    builder.Services.AddSingleton(isAdmin ? new SignUpOptions() : SignUpOptions.From(builder.Configuration, smtp, turnstile, requireHttps));
    builder.Services.AddSingleton<IMailSender, SmtpMailSender>();
    builder.Services.AddSingleton<MailQueue>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<MailQueue>());
    builder.Services.AddHostedService<SignUpHousekeeping>();
    builder.Services.AddHttpClient<IHumanCheck, TurnstileCheck>(c => c.Timeout = TimeSpan.FromSeconds(10));
    builder.Services.AddSingleton(sp => new SignUpCookie(sp.GetRequiredService<IDataProtectionProvider>(), requireHttps));
    builder.Services.AddScoped<SignUpService>();
    builder.Services.AddScoped<LinkCodeService>();
    builder.Services.AddScoped<OwnerInviteService>();
    builder.Services.AddHostedService<OwnerInviteMailer>();
    builder.Services.AddScoped<PasswordResetService>();
    builder.Services.AddScoped<RememberedDeviceService>();
    builder.Services.AddScoped<OwnerProfileService>();
    builder.Services.AddSingleton<PasswordResetQueue>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<PasswordResetQueue>());
    builder.Services.AddSingleton<AppDownloads>();
    builder.Services.AddPortalRateLimits(builder.Configuration);

    // Optional "Sign in with Google" (still asks the authenticator code). Off unless both values are set in the server's .env.
    var google = PortalGoogle.IsConfigured(builder.Configuration);
    if (google)
    {
        auth.AddPortalGoogle(builder.Configuration, requireHttps);
    }

    builder.Services.AddSingleton(new PortalFeatures(google));

    // Where customers of QR orders go (docs/SPRINT-48.md); the posters are printed with it. Without it, or without the robot check, nobody can order.
    builder.Services.AddSingleton(new OrderAddress(builder.Configuration["Portal:OrderHost"], turnstile.IsConfigured));
    builder.Services.AddAuthorizationBuilder()
        .AddPolicy(PortalClaims.PasswordOnly, p => p.RequireAuthenticatedUser())
        .AddPolicy(PortalClaims.SignedInWithCode, p => p.RequireAuthenticatedUser().RequireClaim("amr", "mfa"))
        .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireClaim("amr", "mfa").Build());
    builder.Services.AddCascadingAuthenticationState();

    // Cookie and antiforgery keys survive restarts (a volume in Docker); otherwise everyone is signed out on update.
    var dp = builder.Services.AddDataProtection().SetApplicationName("TindahanMate.Portal");
    if (builder.Configuration["Portal:KeysPath"] is { Length: > 0 } keys)
    {
        dp.PersistKeysToFileSystem(new DirectoryInfo(keys));
    }

    builder.Services.AddHealthChecks().AddDbContextCheck<PortalIdentityDbContext>("postgres");
    builder.Services.AddRazorComponents();
    builder.Services.AddTrustedProxyHeaders(builder.Configuration);
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<BackupStatusReader>();

    // The largest form here is a few pages of text; the only file is a small product picture (js/picture.js).
    builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 1024 * 1024);

    var app = builder.Build();

    if (isAdmin)
    {
        return await PortalCli.RunAsync(app.Services, args, Console.Out);
    }

    if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>().Database.MigrateAsync();
    }

    app.UseForwardedHeaders();
    if (!app.Environment.IsDevelopment())
    {
        app.UseExceptionHandler("/error", createScopeForErrors: true);
        if (requireHttps)
        {
            app.UseHsts();
        }
    }

    // Security headers: nothing from other sites (except the robot check, when it is on), no framing, no sniffing.
    var robotCheck = turnstile.IsConfigured ? " " + TurnstileCheck.Host : string.Empty;
    app.Use(async (context, next) =>
    {
        var h = context.Response.Headers;
        h.ContentSecurityPolicy = $"default-src 'self'; img-src 'self' data:; style-src 'self'; script-src 'self'{robotCheck}; frame-src 'self'{robotCheck}; " +
                                  "frame-ancestors 'none'; form-action 'self'; base-uri 'self'";
        h.XContentTypeOptions = "nosniff";
        h.XFrameOptions = "DENY";
        h["Referrer-Policy"] = "no-referrer";
        // The camera reads barcodes on Receive delivery; the browser still asks first. For every page, because moving between pages keeps the first one's rule.
        h["Permissions-Policy"] = "camera=(self), microphone=(), geolocation=()";

        // Cloudflare otherwise turns every email address on a page into a link to its own "Email Protection" page. Added last, because
        // the pages set their own Cache-Control.
        context.Response.OnStarting(() =>
        {
            if (context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
            {
                h.CacheControl = StringValues.IsNullOrEmpty(h.CacheControl) ? "no-transform" : h.CacheControl + ", no-transform";
            }

            return Task.CompletedTask;
        });
        await next();
    });

    app.UsePageProblems();
    app.UseSerilogRequestLogging();
    app.UseServerErrorLog("portal", user => Guid.TryParse(user.FindFirst(PortalClaims.Tenant)?.Value, out var id) ? id : null);
    app.UseRateLimiter();
    app.UseAuthentication();
    app.Use(async (context, next) =>
    {
        // The database shows this request the signed-in owner's account only (Sprint 11); before sign-in, nobody's.
        if (Guid.TryParse(context.User.FindFirst(PortalClaims.Tenant)?.Value, out var tenant) && tenant != Guid.Empty)
        {
            context.RequestServices.GetRequiredService<UniversalPOS.Application.Abstractions.Devices.ITenantScope>().Enter(tenant);
        }

        await next();
    });
    app.Use(UnlinkedOwners.InvokeAsync);
    app.UseRealNotFound();
    app.UseAuthorization();
    app.UseAntiforgery();

    app.MapStaticAssets().AllowAnonymous();
    app.MapHealthChecks("/health").AllowAnonymous();
    app.MapPost("/logout", async (SignInManager<PortalUser> signIn) =>
    {
        await signIn.SignOutAsync();
        return Results.LocalRedirect("/login");
    }).RequireAuthorization(PortalClaims.PasswordOnly);
    if (google)
    {
        app.MapPortalGoogle();
    }

    // Monthly file for the accountant (Step 2 part B). Covered by the fallback policy (signed in with 2FA), like the pages.
    app.MapGet("/reports/monthly.csv", async (HttpContext http, UniversalPOS.Application.Portal.PortalMonthlyExportHandler export, string? month, Guid? store) =>
    {
        if (month is null || !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var first) || first.Year < 2020)
        {
            return Results.BadRequest("Choose a month.");
        }

        var rows = await export.DaysAsync(http.User.Actor(), store, first.Year, first.Month, http.RequestAborted);
        return Results.File(UniversalPOS.Application.Portal.PortalMonthlyExportHandler.ToCsv(rows), "text/csv; charset=utf-8", $"tindahanmate-sales-{month}.csv");
    });
    app.MapGet("/inventory.csv", async (HttpContext http, UniversalPOS.Application.Portal.PortalInventoryHandler inventory) =>
    {
        var view = await inventory.GetAsync(http.User.Actor(), InventoryAddress.Read(http.Request.Query), http.RequestAborted);
        return Results.File(UniversalPOS.Application.Portal.PortalInventoryHandler.ToCsv(view), "text/csv; charset=utf-8", $"tindahanmate-inventory-{view.From:yyyyMMdd}-{view.To:yyyyMMdd}.csv");
    });
    app.MapGet("/deliveries.csv", async (HttpContext http, UniversalPOS.Application.Portal.PortalDeliveriesHandler deliveries) =>
    {
        var view = await deliveries.GetAsync(http.User.Actor(), DeliveriesAddress.Read(http.Request.Query), http.RequestAborted);
        return Results.File(UniversalPOS.Application.Portal.PortalDeliveriesHandler.ToCsv(view), "text/csv; charset=utf-8", $"tindahanmate-deliveries-{view.From:yyyyMMdd}-{view.To:yyyyMMdd}.csv");
    });
    app.MapGet("/updates/{file}", (string file, AppDownloads apps, CancellationToken stop) => apps.SendAsync(file, stop)).AllowAnonymous();
    app.MapDeliveryKeep();
    app.MapPictureFiles();
    app.MapRazorComponents<App>();

    await app.RunAsync();
    return 0;
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Portal terminated unexpectedly");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

/// <summary>Entry point marker for WebApplicationFactory in tests.</summary>
public partial class Program;
