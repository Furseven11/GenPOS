using System.Threading.Channels;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace UniversalPOS.Admin.Portal;

/// <summary>A plain-text email. <paramref name="Kind"/> is what the log says; the address and text are never logged.</summary>
public sealed record PortalMail(string Kind, string To, string Subject, string Text);

public interface IMailSender
{
    Task SendAsync(PortalMail mail, CancellationToken cancellationToken);
}

/// <summary><c>Portal:Smtp</c>. The password comes from the server's .env only.</summary>
public sealed class SmtpOptions
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 465;
    public string User { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;

    /// <summary>Sender address; the user when left out.</summary>
    public string From { get; set; } = string.Empty;

    public string Sender => string.IsNullOrWhiteSpace(From) ? User : From;

    public bool IsConfigured => Host.Length > 0 && User.Length > 0 && Password.Length > 0;
}

public sealed class SmtpMailSender(SmtpOptions options) : IMailSender
{
    public async Task SendAsync(PortalMail mail, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mail);
        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress("TindahanMate POS", options.Sender));
        message.To.Add(new MailboxAddress(string.Empty, mail.To));
        message.Subject = mail.Subject;
        message.Body = new TextPart("plain") { Text = mail.Text };
        using var client = new SmtpClient { Timeout = 20_000 };
        // TLS always: at once on 465, otherwise STARTTLS, which fails when the server doesn't offer it.
        await client.ConnectAsync(options.Host, options.Port, options.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls,
            cancellationToken);
        await client.AuthenticateAsync(options.User, options.Password, cancellationToken);
        await client.SendAsync(new SendRequest(message), cancellationToken);
        await client.DisconnectAsync(true, cancellationToken);
    }
}

/// <summary>
/// Sends in the background, so a page answers equally fast whether an email goes out or not (it would tell strangers which
/// addresses have an account), and a slow mail server never holds a page.
/// </summary>
public sealed partial class MailQueue(IMailSender sender, ILogger<MailQueue> logger) : BackgroundService
{
    private static readonly TimeSpan[] Waits = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    private readonly Channel<PortalMail> _mails = Channel.CreateBounded<PortalMail>(new BoundedChannelOptions(200) { SingleReader = true });

    public void Enqueue(PortalMail mail)
    {
        ArgumentNullException.ThrowIfNull(mail);
        if (!_mails.Writer.TryWrite(mail))
        {
            LogDropped(logger, mail.Kind);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var mail in _mails.Reader.ReadAllAsync(stoppingToken))
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    await sender.SendAsync(mail, stoppingToken);
                    LogSent(logger, mail.Kind);
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // The type only: a mail server's answer can repeat the address.
                    LogFailed(logger, mail.Kind, attempt + 1, ex.GetType().Name);
                    if (attempt >= Waits.Length || ex is AuthenticationException)
                    {
                        break;
                    }

                    await Task.Delay(Waits[attempt], stoppingToken);
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Email sent: {Kind}")]
    private static partial void LogSent(ILogger logger, string kind);

    [LoggerMessage(Level = LogLevel.Error, Message = "Email not sent: {Kind}, try {Attempt}, {Error}. Check Portal:Smtp and the mailbox.")]
    private static partial void LogFailed(ILogger logger, string kind, int attempt, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Email dropped, too many are waiting: {Kind}")]
    private static partial void LogDropped(ILogger logger, string kind);
}
