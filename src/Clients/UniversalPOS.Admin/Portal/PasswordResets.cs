using System.Text;
using System.Threading.Channels;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>
/// "Forgot your password?" (docs/SPRINT-22.md): emails an owner a link to choose a new password. The link changes the password
/// only. The authenticator code is still asked at sign-in, so someone who can read the owner's email still can't get in.
/// </summary>
public sealed class PasswordResetService(
    PortalIdentityDbContext db,
    UserManager<PortalUser> users,
    IPortalAuditLog audit,
    MailQueue mails,
    SignUpOptions options,
    IClock clock,
    IConfiguration configuration,
    ILogger<PasswordResetService> logger)
{
    public static readonly TimeSpan LinkLife = TimeSpan.FromHours(1);

    /// <summary>
    /// Emails the link, or nothing: unknown address, too many emails, or a sign-in that was never finished on an address nobody
    /// proved. Runs in the background (<see cref="PasswordResetQueue"/>), so the page can't tell which.
    /// </summary>
    public async Task SendAsync(string email, CancellationToken cancellationToken = default)
    {
        var user = await users.FindByEmailAsync(email);
        if (user?.Email is not { } to)
        {
            return;
        }

        if (!user.TwoFactorEnabled && !user.EmailConfirmed)
        {
            // No authenticator would stop a stranger whose address was typed by mistake. The provider sorts this one out.
            await audit.WriteAsync(user.TenantId, user.Id, "portal.password_link_refused", "email not confirmed", cancellationToken);
            return;
        }

        // The same counts as sign-up emails: they leave from one mailbox with one daily limit.
        var (now, address) = (clock.UtcNow, to.ToLowerInvariant());
        var (hour, day) = (now.AddHours(-1), now.AddDays(-1));
        if (await db.SignUpMails.CountAsync(m => m.Email == address && m.At > hour, cancellationToken) >= SignUpService.MailsPerHour
            || await db.SignUpMails.CountAsync(m => m.Email == address && m.At > day, cancellationToken) >= SignUpService.MailsPerAddressPerDay
            || await db.SignUpMails.CountAsync(m => m.At > day, cancellationToken) >= options.MailsPerDay)
        {
            HeldBack(logger, null);
            return;
        }

        db.SignUpMails.Add(new PortalSignUpMail { Id = Guid.CreateVersion7(), Email = address, At = now });
        await db.SaveChangesAsync(cancellationToken);
        var token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await users.GeneratePasswordResetTokenAsync(user)));
        var link = new Uri(BaseAddress, $"reset?user={user.Id:N}&code={token}");
        mails.Enqueue(new PortalMail("password link", to, "Choose a new TindahanMate password", $"""
            Someone, probably you, asked for a new password for the TindahanMate POS owner portal. Choose it here:

            {link}

            The link works once, for {LinkLife.TotalMinutes:0} minutes. After that, sign in with the new password and the code from your authenticator app.

            If you didn't ask for this, ignore this email: your password stays the same. Nobody from TindahanMate will ever ask you for your password or codes.
            """));
        await audit.WriteAsync(user.TenantId, user.Id, "portal.password_link_sent", null, cancellationToken);
    }

    /// <summary>The owner a link belongs to, or null when it was used, has ended or was changed. Opening a link uses nothing up.</summary>
    public async Task<PortalUser?> FindAsync(string? userId, string? code) =>
        Token(code) is { } token && Guid.TryParse(userId, out var id) && await users.FindByIdAsync(id.ToString()) is { } user
        && await users.VerifyUserTokenAsync(user, users.Options.Tokens.PasswordResetTokenProvider, UserManager<PortalUser>.ResetPasswordTokenPurpose, token)
            ? user : null;

    /// <summary>
    /// Saves the new password. That ends this link and every other one, and open sessions are signed out at their next check
    /// (within 30 minutes). Null when it worked, otherwise what to tell the owner.
    /// </summary>
    public async Task<string?> ChangeAsync(PortalUser user, string? code, string password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        // Saved together with the password. The link proved the address, and wrong tries with the forgotten password no longer count.
        (user.EmailConfirmed, user.MustChoosePassword, user.LockoutEnd, user.AccessFailedCount) = (true, false, null, 0);
        var result = await users.ResetPasswordAsync(user, Token(code) ?? string.Empty, password);
        if (!result.Succeeded)
        {
            return result.Errors.Any(e => e.Code is nameof(IdentityErrorDescriber.InvalidToken) or nameof(IdentityErrorDescriber.ConcurrencyFailure))
                ? "This link was already used or has ended. Ask for a new one."
                : string.Join(" ", result.Errors.Select(e => e.Description));
        }

        await audit.WriteAsync(user.TenantId, user.Id, "portal.password_changed", "emailed link", cancellationToken);
        mails.Enqueue(new PortalMail("password changed", user.Email!, "Your TindahanMate password was changed", """
            The password of your TindahanMate POS owner portal was just changed with a link sent to this address.

            If this wasn't you, write to possupport@fourseventechnology.com at once.
            """));
        return null;
    }

    private Uri BaseAddress => new(configuration["Portal:PublicUrl"] is { Length: > 0 } url ? url : "https://pos.fourseventechnology.com/");

    private static string? Token(string? code)
    {
        if (code is not { Length: > 0 and <= 2000 })
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static readonly Action<ILogger, Exception?> HeldBack =
        LoggerMessage.Define(LogLevel.Warning, new EventId(2, "PasswordMailHeldBack"), "A password email was held back by the limits per address or per day");
}

/// <summary>
/// Looks addresses up after the page has answered, one at a time: the page is equally fast for every address, and requests at
/// the same moment can't slip past the limits.
/// </summary>
public sealed partial class PasswordResetQueue(IServiceScopeFactory scopes, ILogger<PasswordResetQueue> logger) : BackgroundService
{
    private readonly Channel<string> _emails = Channel.CreateBounded<string>(new BoundedChannelOptions(200) { SingleReader = true });

    public void Enqueue(string email)
    {
        if (!_emails.Writer.TryWrite(email))
        {
            LogDropped(logger);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var email in _emails.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PasswordResetService>().SendAsync(email, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A password link could not be made")]
    private static partial void LogFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "A request for a password link was dropped, too many are waiting")]
    private static partial void LogDropped(ILogger logger);
}
