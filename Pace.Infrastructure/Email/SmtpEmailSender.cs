using System.Net;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MimeKit;
using Pace.Application.Accounts;

namespace Pace.Infrastructure.Email;

internal sealed class SmtpEmailSender(IConfiguration configuration, bool development, ILogger<SmtpEmailSender> logger)
    : AccountEmailSender
{
    protected override async Task<bool> SendAsync(string email, string displayName, string subject,
        string textBody, string htmlBody, CancellationToken cancellationToken)
    {
        var settings = configuration.GetSection("EmailVerification:Smtp");
        var host = settings["Host"];
        var user = settings["Username"];
        var password = settings["Password"];
        _ = int.TryParse(settings["Port"], out var port);
        var mailpit = bool.TryParse(settings["UseLocalMailpit"], out var useLocalMailpit) && useLocalMailpit;
        var loopback = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));
        if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535 ||
            !MailboxAddress.TryParse(settings["From"], out var from) ||
            (mailpit && (!development || !loopback || port != 1025)) ||
            (!mailpit && (loopback || port == 1025 || string.IsNullOrWhiteSpace(user) || string.IsNullOrEmpty(password))))
        {
            logger.LogWarning("Account email skipped because SMTP settings are missing or disallowed.");
            return false;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var message = new MimeMessage();
            message.From.Add(from);
            message.To.Add(new MailboxAddress(displayName, email));
            message.Subject = subject;
            message.Body = new BodyBuilder
            {
                TextBody = RenderText(displayName, textBody),
                HtmlBody = RenderHtml(displayName, subject, htmlBody)
            }.ToMessageBody();

            using var smtp = new SmtpClient();
            await smtp.ConnectAsync(host, port, mailpit ? SecureSocketOptions.None :
                port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls, timeout.Token);
            if (!mailpit)
            {
                await smtp.AuthenticateAsync(user!, password!, timeout.Token);
            }
            await smtp.SendAsync(FormatOptions.Default, new SmtpSendRequest(message), timeout.Token);
            return true;
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or
            SmtpCommandException or SmtpProtocolException or MailKit.Security.AuthenticationException or
            System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException or SslHandshakeException or ArgumentException)
        {
            logger.LogWarning("Account email delivery failed.");
            return false;
        }
    }
}
