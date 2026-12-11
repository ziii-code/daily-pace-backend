using System.Net;
using Pace.Application.Accounts;

namespace Pace.Infrastructure.Email;

internal abstract class AccountEmailSender : IEmailSender, IPasswordRecoveryEmailSender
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

    protected abstract Task<bool> SendAsync(string email, string displayName, string subject,
        string textBody, string htmlBody, CancellationToken cancellationToken);

    protected static string RenderText(string displayName, string textBody) =>
        $"Hi {displayName},\n\n{textBody}";

    protected static string RenderHtml(string displayName, string subject, string htmlBody) =>
        $"""
        <main style="font-family:system-ui,sans-serif;max-width:480px;margin:32px auto">
          <h1>{WebUtility.HtmlEncode(subject)}</h1>
          <p>Hi {WebUtility.HtmlEncode(displayName)},</p>
          {htmlBody}
        </main>
        """;
}
