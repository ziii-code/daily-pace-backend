using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace Pace.Infrastructure.Email;

internal sealed class ResendEmailSettings
{
    public ResendEmailSettings(IConfiguration configuration)
    {
        var key = configuration["EmailVerification:Resend:ApiKey"];
        if (string.IsNullOrWhiteSpace(key) || !key.StartsWith("re_", StringComparison.Ordinal) ||
            key.Length == 3 || key.Skip(3).Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '_' and not '-'))
        {
            throw new InvalidOperationException("EmailVerification:Resend:ApiKey must be a valid Resend API key.");
        }

        var from = configuration["EmailVerification:Resend:From"];
        if (string.IsNullOrWhiteSpace(from) || from.Contains('\r') || from.Contains('\n') ||
            !MailboxAddress.TryParse(from, out var mailbox) ||
            !mailbox.Address.Contains('@'))
        {
            throw new InvalidOperationException("EmailVerification:Resend:From must be a sender email address.");
        }

        ApiKey = key;
        From = mailbox.ToString();
    }

    public string ApiKey { get; }
    public string From { get; }
}

internal sealed class ResendEmailSender(HttpClient client, ResendEmailSettings settings, ILogger<ResendEmailSender> logger)
    : AccountEmailSender, IDisposable
{
    internal const string ClientName = "DailyPace.Resend";

    public void Dispose() => client.Dispose();

    protected override async Task<bool> SendAsync(string email, string displayName, string subject,
        string textBody, string htmlBody, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        request.Content = JsonContent.Create(new
        {
            from = settings.From,
            to = new[] { email },
            subject,
            text = RenderText(displayName, textBody),
            html = RenderHtml(displayName, subject, htmlBody)
        });

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            logger.LogWarning("Resend declined an account email with HTTP status {StatusCode}.", (int)response.StatusCode);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException)
        {
            logger.LogWarning("Resend account email delivery failed.");
        }

        return false;
    }
}
