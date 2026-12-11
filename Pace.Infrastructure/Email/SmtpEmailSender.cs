using System.Net;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MimeKit;
using Pace.Application.Accounts;

namespace Pace.Infrastructure.Email;

internal sealed class SmtpEmailSender(IConfiguration configuration, bool development, ILogger<SmtpEmailSender> logger)
    : IEmailSender, IPasswordRecoveryEmailSender
{
    public Task<bool> SendVerificationAsync(string email, string displayName, string code, CancellationToken cancellationToken) =>
        SendAsync(email, displayName, "Verify your Daily Pace email",
            $"Your Daily Pace verification code is {code}. It expires in 10 minutes.\n\nIf you did not request this code, you can ignore this email.",
            $"<p>Enter this code to verify your email. It expires in 10 minutes.</p>{CodeBlock(code)}<p>If you did not request this code, you can ignore this email.</p>",
            cancellationToken);

    public Task<bool> SendResetCodeAsync(string email, string name, string code, CancellationToken cancellationToken) =>
        SendAsync(email, name, "Reset your Daily Pace password",
            $"Your Daily Pace password reset code is {code}. It expires in 10 minutes.\n\nIf you did not request this code, you can ignore this email.",
            $"<p>Enter this code to reset your password. It expires in 10 minutes.</p>{CodeBlock(code)}<p>If you did not request this code, you can ignore this email.</p>",
            cancellationToken);

    public Task<bool> SendPasswordChangedAsync(string email, string name, CancellationToken cancellationToken) =>
        SendAsync(email, name, "Your Daily Pace password was changed",
            "Your password was changed and existing sessions were signed out. If you did not make this change, secure your email account and contact support.",
            "<p>Your password was changed and existing sessions were signed out.</p><p>If you did not make this change, secure your email account and contact support.</p>",
            cancellationToken);

    private static string CodeBlock(string code) =>
        $"<p style=\"font-size:28px;font-weight:bold;letter-spacing:.2em\">{WebUtility.HtmlEncode(code)}</p>";

    private async Task<bool> SendAsync(string email, string displayName, string subject,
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
                TextBody = $"Hi {displayName},\n\n{textBody}",
                HtmlBody = $"""
                    <main style="font-family:system-ui,sans-serif;max-width:480px;margin:32px auto">
                      <h1>{WebUtility.HtmlEncode(subject)}</h1>
                      <p>Hi {WebUtility.HtmlEncode(displayName)},</p>
                      {htmlBody}
                    </main>
                    """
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
