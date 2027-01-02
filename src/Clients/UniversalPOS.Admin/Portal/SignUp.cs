using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>Store owners making their own account (docs/SPRINT-11.md §2 and §5). Closed unless the server owner opens it.</summary>
public sealed class SignUpOptions
{
    public bool Open { get; init; }

    /// <summary>Where the server owner hears about new accounts and trials that end. Empty = no notices.</summary>
    public string AdminEmail { get; init; } = string.Empty;

    /// <summary>Emails to all sign-ups together in 24 hours. Hostinger's trial mailbox allows 100 a day in all.</summary>
    public int MailsPerDay { get; init; } = 80;

    /// <summary>Reads the settings and refuses to start an open sign-up without its protections.</summary>
    public static SignUpOptions From(IConfiguration configuration, SmtpOptions smtp, TurnstileOptions turnstile, bool requireHttps)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(smtp);
        ArgumentNullException.ThrowIfNull(turnstile);
        var options = new SignUpOptions
        {
            Open = configuration.GetValue("Portal:SignUpOpen", false),
            AdminEmail = configuration["Portal:AdminEmail"]?.Trim() ?? string.Empty,
            MailsPerDay = configuration.GetValue("Portal:SignUpMailsPerDay", 80),
        };
        if (options.Open)
        {
            var missing = new List<string>();
            if (!requireHttps) { missing.Add("HTTPS (Portal:RequireHttps=true)"); }
            if (!smtp.IsConfigured) { missing.Add("the mailbox for codes (Portal:Smtp)"); }
            if (!turnstile.IsConfigured) { missing.Add("the robot check (Portal:Turnstile)"); }
            if (missing.Count > 0)
            {
                throw new InvalidOperationException("Portal:SignUpOpen needs " + string.Join(", ", missing) + ".");
            }
        }

        return options;
    }
}

public enum SignUpCodeResult
{
    Ok,
    Wrong,

    /// <summary>Too old or too many wrong codes: ask for a new one.</summary>
    NewCodeNeeded,

    /// <summary>The sign-up is gone (24 hours) or never was.</summary>
    StartAgain,
}

/// <summary>
/// Sign-up by email or Google. No answer on a page tells whether an address already has an account: the page and its speed are
/// the same, and only the email itself says so.
/// </summary>
public sealed class SignUpService(
    PortalIdentityDbContext db,
    UserManager<PortalUser> users,
    IPasswordHasher<PortalUser> hasher,
    IPortalAuditLog audit,
    MailQueue mails,
    SignUpOptions options,
    IClock clock,
    ILogger<SignUpService> logger)
{
    public const int MaxWrongCodes = 5;
    public const int MailsPerHour = 3;
    public const int MailsPerAddressPerDay = 6;
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan KeepUnverified = TimeSpan.FromHours(24);

    private static readonly PortalUser Nobody = new();

    public async Task<Guid> StartAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        var row = new PortalSignUp
        {
            Id = Guid.CreateVersion7(), Email = Normalize(email), PasswordHash = hasher.HashPassword(Nobody, password),
            TermsVersion = PortalLegal.Version, CreatedAt = clock.UtcNow,
        };
        db.SignUps.Add(row);
        await SendCodeAsync(row, cancellationToken);
        return row.Id;
    }

    public async Task<bool> ResendAsync(Guid id, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        if (await FindAsync(id, cancellationToken) is not { } row)
        {
            return false;
        }

        await SendCodeAsync(row, cancellationToken);
        return true;
    }

    public async Task<string?> EmailOfAsync(Guid id, CancellationToken cancellationToken = default) => (await FindAsync(id, cancellationToken))?.Email;

    public async Task<(SignUpCodeResult Result, PortalUser? User)> VerifyAsync(Guid id, string code, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        if (await FindAsync(id, cancellationToken) is not { } row)
        {
            return (SignUpCodeResult.StartAgain, null);
        }

        // The try is counted before the code is looked at, so many requests at once don't get more tries.
        var counted = await db.SignUps.Where(s => s.Id == id && s.WrongCodes < MaxWrongCodes)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.WrongCodes, s => s.WrongCodes + 1), cancellationToken);
        if (counted == 0 || row.CodeExpiresAt is not { } until || until <= clock.UtcNow)
        {
            return (SignUpCodeResult.NewCodeNeeded, null);
        }

        // A stand-in hash when there is nothing to match, so it takes as long.
        var matches = hasher.VerifyHashedPassword(Nobody, row.CodeHash ?? row.PasswordHash, code) != PasswordVerificationResult.Failed;
        if (row.CodeHash is null || !matches)
        {
            return (SignUpCodeResult.Wrong, null);
        }

        var user = await CreateOwnerAsync(row.Email, row.PasswordHash, null, row.TermsVersion, cancellationToken);
        return user is null ? (SignUpCodeResult.StartAgain, null) : (SignUpCodeResult.Ok, user);
    }

    /// <summary>
    /// Google already proved the address. Null when it has an account; telling so is fine here, the visitor owns the address.
    /// </summary>
    public Task<PortalUser?> StartWithGoogleAsync(string email, UserLoginInfo login, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(login);
        return CreateOwnerAsync(Normalize(email), null, login, PortalLegal.Version, cancellationToken);
    }

    /// <summary>The account and its owner in one transaction. The trial's days start later, with the first device.</summary>
    private async Task<PortalUser?> CreateOwnerAsync(string email, string? passwordHash, UserLoginInfo? login, string termsVersion, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        var created = await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            var now = clock.UtcNow;
            var user = new PortalUser
            {
                Id = Guid.CreateVersion7(), UserName = email, Email = email, EmailConfirmed = true, AccountId = Guid.CreateVersion7(),
                PasswordHash = passwordHash, MustFinishSetup = true, MustChoosePassword = false, TermsVersion = termsVersion, TermsAcceptedAt = now,
                CreatedAt = now, LockoutEnabled = true,
            };
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var opened = (await db.Database.SqlQuery<bool>($"SELECT platform.open_trial({user.AccountId}, {email}, {now}) AS \"Value\"").ToListAsync(ct)).Single();
            if (!opened || !(await users.CreateAsync(user)).Succeeded || (login is not null && !(await users.AddLoginAsync(user, login)).Succeeded))
            {
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                return null;
            }

            await db.SignUps.Where(s => s.Email == email).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
            return user;
        });
        if (created is not null)
        {
            await audit.WriteAsync(null, created.Id, "portal.signed_up", $"{(login is null ? "email" : "google")}, account {created.AccountId}, terms {termsVersion}", ct);
            Notify("new account notice", "New TindahanMate account", $"""
                {email} made a free trial account{(login is null ? string.Empty : " with Google")}.

                Its trial days start when the first device is linked.
                """);
        }

        return created;
    }

    /// <summary>Removes sign-ups that were never verified, and tells the server owner once about each trial that is about to end.</summary>
    public async Task HousekeepAsync(CancellationToken cancellationToken = default)
    {
        var before = clock.UtcNow - KeepUnverified;
        await db.SignUps.Where(s => s.CreatedAt < before).ExecuteDeleteAsync(cancellationToken);
        await db.SignUpMails.Where(m => m.At < before).ExecuteDeleteAsync(cancellationToken);
        if (options.AdminEmail.Length == 0)
        {
            return;
        }

        var ending = await db.Database.SqlQuery<EndingAccount>(
            $"SELECT owner_email, business, plan, ends_at FROM platform.take_end_notices({clock.UtcNow}, {EndNoticeDays})").ToListAsync(cancellationToken);
        if (ending.Count > 0)
        {
            Notify("trial end notice", "TindahanMate accounts ending soon", string.Join("\n", ending.Select(e =>
                $"{e.EndsAt.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}  {e.Plan}  {e.Business ?? "(no device yet)"}  {e.OwnerEmail}")) +
                "\n\nTimes are Philippine time. New sales stop after the plan's grace days. Extend or upgrade on the server: tm-admin.sh account extend, account set-plan.");
        }
    }

    public const int EndNoticeDays = 5;

    private sealed record EndingAccount(string? OwnerEmail, string? Business, string Plan, DateTimeOffset EndsAt);

    private async Task SendCodeAsync(PortalSignUp row, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var hash = hasher.HashPassword(Nobody, code); // made in every case, so the page is as slow for a known address
        var known = await users.FindByEmailAsync(row.Email) is not null;
        var (hour, day) = (now.AddHours(-1), now.AddDays(-1));
        var allowed = await db.SignUpMails.CountAsync(m => m.Email == row.Email && m.At > hour, ct) < MailsPerHour
                      && await db.SignUpMails.CountAsync(m => m.Email == row.Email && m.At > day, ct) < MailsPerAddressPerDay
                      && await db.SignUpMails.CountAsync(m => m.At > day, ct) < options.MailsPerDay;
        if (!allowed)
        {
            // The last code, if any, stays valid. The page always says to try again later when nothing arrives.
            LogHeldBack(logger);
            await db.SaveChangesAsync(ct);
            return;
        }

        (row.CodeHash, row.CodeExpiresAt, row.WrongCodes) = (known ? null : hash, now + CodeLife, 0);
        db.SignUpMails.Add(new PortalSignUpMail { Id = Guid.CreateVersion7(), Email = row.Email, At = now });
        await db.SaveChangesAsync(ct);
        mails.Enqueue(known
            ? new PortalMail("sign-up for a known address", row.Email, "You already have a TindahanMate account", """
                Someone, probably you, tried to sign up for TindahanMate POS with this email address. It already has an account.

                Sign in at https://pos.fourseventechnology.com/login with your password or with Google. If it wasn't you, you can ignore this email.
                """)
            : new PortalMail("sign-up code", row.Email, $"{code} is your TindahanMate code", $"""
                Your code to finish signing up for TindahanMate POS:

                {code}

                It works for {CodeLife.TotalMinutes:0} minutes. Nobody from TindahanMate will ever ask you for it. If you didn't sign up, ignore this email and no account is made.
                """));
    }

    private void Notify(string kind, string subject, string text)
    {
        if (options.AdminEmail.Length > 0)
        {
            mails.Enqueue(new PortalMail(kind, options.AdminEmail, subject, text));
        }
    }

    private async Task<PortalSignUp?> FindAsync(Guid id, CancellationToken ct)
    {
        var after = clock.UtcNow - KeepUnverified;
        return await db.SignUps.FirstOrDefaultAsync(s => s.Id == id && s.CreatedAt > after, ct);
    }

    private void EnsureOpen()
    {
        if (!options.Open)
        {
            throw new InvalidOperationException("Sign-up is closed.");
        }
    }

    private static string Normalize(string email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    private static readonly Action<ILogger, Exception?> HeldBack =
        LoggerMessage.Define(LogLevel.Warning, new EventId(1, "SignUpMailHeldBack"), "A sign-up email was held back by the limits per address or per day");

    private static void LogHeldBack(ILogger logger) => HeldBack(logger, null);
}

/// <summary>Which sign-up this browser is finishing: a protected cookie, so nobody can try codes for another sign-up.</summary>
public sealed class SignUpCookie(IDataProtectionProvider protection, bool secure)
{
    private string Name { get; } = PortalCookies.Name("tm_signup", secure);
    private readonly ITimeLimitedDataProtector _protector = protection.CreateProtector("TindahanMate.Portal.SignUp.v1").ToTimeLimitedDataProtector();

    private CookieOptions Options => new() { HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = secure, Path = "/" };

    public void Set(HttpContext http, Guid id)
    {
        ArgumentNullException.ThrowIfNull(http);
        http.Response.Cookies.Append(Name, _protector.Protect(id.ToString(), SignUpService.KeepUnverified), Options);
    }

    public void Clear(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        http.Response.Cookies.Delete(Name, Options);
    }

    public Guid? Read(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        try
        {
            return http.Request.Cookies[Name] is { Length: > 0 } value && Guid.TryParse(_protector.Unprotect(value), out var id) ? id : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>Runs <see cref="SignUpService.HousekeepAsync"/> every hour.</summary>
public sealed partial class SignUpHousekeeping(IServiceScopeFactory scopes, ILogger<SignUpHousekeeping> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SignUpService>().HousekeepAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Sign-up housekeeping failed; it runs again in an hour")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}

/// <summary>The terms and the privacy notice shown at sign-up. A changed text gets a new version, which is kept with each owner.</summary>
public static class PortalLegal
{
    public const string Version = "2026-12-22-draft";
}
