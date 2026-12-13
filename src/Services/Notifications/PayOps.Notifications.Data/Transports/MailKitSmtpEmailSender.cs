using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace PayOps.Notifications.Data.Transports;

/// <summary>
/// MailKit SMTP email sender. When Notifications:EmailEnabled is false, logs the email safely without opening a socket.
/// </summary>
public sealed class MailKitSmtpEmailSender(
    IOptions<NotificationsOptions> options,
    ILogger<MailKitSmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string toAddress, string? toName, string subject, string plainTextBody, string htmlBody, CancellationToken ct)
    {
        var cfg = options.Value;
        if (!cfg.EmailEnabled)
        {
            logger.LogInformation("Email delivery disabled (logging only): To={To} Subject={Subject}", toAddress, subject);
            return;
        }

        if (string.IsNullOrWhiteSpace(cfg.Smtp.Host))
            throw new InvalidOperationException("Notifications:Smtp:Host is not configured.");

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(cfg.Smtp.FromName, cfg.Smtp.FromAddress));
        message.To.Add(new MailboxAddress(toName ?? toAddress, toAddress));
        message.Subject = subject;
        message.Body = new BodyBuilder { TextBody = plainTextBody, HtmlBody = htmlBody }.ToMessageBody();

        using var client = new SmtpClient();
        var secure = cfg.Smtp.UseStartTls ? SecureSocketOptions.StartTlsWhenAvailable : SecureSocketOptions.None;
        await client.ConnectAsync(cfg.Smtp.Host, cfg.Smtp.Port, secure, ct);
        if (!string.IsNullOrWhiteSpace(cfg.Smtp.Username))
            await client.AuthenticateAsync(cfg.Smtp.Username, cfg.Smtp.Password ?? string.Empty, ct);
        await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
    }
}
