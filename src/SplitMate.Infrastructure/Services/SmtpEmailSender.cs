using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using SplitMate.Application.Common;

namespace SplitMate.Infrastructure.Services;

/// <summary>
/// Sends email through any SMTP provider (e.g. Brevo's free plan: smtp-relay.brevo.com:587).
/// When no host is configured, emails are written to the log instead.
/// </summary>
internal sealed class SmtpEmailSender(IOptions<EmailOptions> options, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    private readonly EmailOptions settings = options.Value;

    public bool IsEnabled => !string.IsNullOrWhiteSpace(settings.Host);

    public async Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct = default)
    {
        if (PhoneNumbers.IsPhoneOnlyEmail(to)) return; // phone-only accounts have no real inbox
        if (!IsEnabled)
        {
            logger.LogInformation("Email disabled; would send '{Subject}' to {To}", subject, to);
            return;
        }

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(settings.FromName, settings.FromEmail));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.Body = new BodyBuilder
        {
            HtmlBody = $"""
                <div style="font-family:Arial,sans-serif;font-size:15px;color:#222;max-width:520px">
                  <div style="font-size:22px;font-weight:bold;color:#1aa37a;margin-bottom:16px">Nuvoro</div>
                  {htmlBody}
                </div>
                """
        }.ToMessageBody();

        using var client = new SmtpClient();
        await client.ConnectAsync(settings.Host!, settings.Port,
            settings.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable, ct);
        if (!string.IsNullOrWhiteSpace(settings.UserName))
            await client.AuthenticateAsync(settings.UserName, settings.Password ?? string.Empty, ct);
        await client.SendAsync(new SmtpSendRequest(message), ct);
        await client.DisconnectAsync(true, ct);
    }
}
