using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Pace.Infrastructure.Email.Outbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace Pace.Infrastructure.Email;

internal sealed class MailgunEmailSettings
{
    public MailgunEmailSettings(IConfiguration configuration)
    {
        var key = configuration["EmailVerification:Mailgun:ApiKey"];
        if (string.IsNullOrEmpty(key) || key.Any(character => character is < '!' or > '~'))
            throw new InvalidOperationException("EmailVerification:Mailgun:ApiKey must be a Mailgun API key.");

        var domain = configuration["EmailVerification:Mailgun:Domain"];
        if (domain is not { Length: <= 253 } || !domain.Contains('.') ||
            domain.Split('.').Any(label => label.Length is < 1 or > 63 || label[0] == '-' || label[^1] == '-' ||
                label.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-')) ||
            Uri.CheckHostName(domain) != UriHostNameType.Dns)
            throw new InvalidOperationException("EmailVerification:Mailgun:Domain must be a sending domain without a scheme or path.");

        var host = configuration["EmailVerification:Mailgun:Region"]?.ToUpperInvariant() switch
        {
            "US" => "api.mailgun.net",
            "EU" => "api.eu.mailgun.net",
            "AU" => "api.au.mailgun.net",
            _ => throw new InvalidOperationException("EmailVerification:Mailgun:Region must be US, EU or AU.")
        };

        var from = configuration["EmailVerification:Mailgun:From"];
        if (string.IsNullOrWhiteSpace(from) || from.Contains('\r') || from.Contains('\n') ||
            !MailboxAddress.TryParse(from, out var mailbox) || !mailbox.Address.Contains('@'))
            throw new InvalidOperationException("EmailVerification:Mailgun:From must be a sender email address.");

        Endpoint = new Uri($"https://{host}/v3/{domain.ToLowerInvariant()}/messages");
        Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes($"api:{key}")));
        From = mailbox.ToString();
    }

    public Uri Endpoint { get; }
    public AuthenticationHeaderValue Authorization { get; }
    public string From { get; }
}

internal sealed class MailgunEmailSender(HttpClient client, MailgunEmailSettings settings, ILogger<MailgunEmailSender> logger)
    : AccountEmailSender, IDisposable
{
    internal const string ClientName = "DailyPace.Mailgun";

    internal Guid? CorrelationId { get; set; }
    internal SendResult Outcome { get; private set; } = new(Disposition.Ambiguous);

    public void Dispose() => client.Dispose();

    protected override async Task<bool> SendAsync(string email, string displayName, string subject,
        string textBody, string htmlBody, CancellationToken cancellationToken)
    {
        Outcome = new(Disposition.Ambiguous);
        using var form = new MultipartFormDataContent();
        if (CorrelationId is { } id)
            form.Add(new StringContent(id.ToString("N")), "v:delivery_id");
        form.Add(new StringContent(settings.From), "from");
        form.Add(new StringContent(email), "to");
        form.Add(new StringContent(subject), "subject");
        form.Add(new StringContent(RenderText(displayName, textBody)), "text");
        form.Add(new StringContent(RenderHtml(displayName, subject, htmlBody)), "html");

        using var request = new HttpRequestMessage(HttpMethod.Post, settings.Endpoint) { Content = form };
        request.Headers.Authorization = settings.Authorization;
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                Outcome = new(Disposition.Accepted);
                if (CorrelationId != null)
                {
                    // A bad receipt cannot turn a successful submission into a retry.
                    try
                    {
                        await response.Content.LoadIntoBufferAsync(8192, cancellationToken);
                        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
                        if (json.RootElement.TryGetProperty("id", out var property) &&
                            property.GetString() is { Length: > 0 and <= 255 } messageId &&
                            messageId.All(c => c is >= '!' and <= '~'))
                            Outcome = new(Disposition.Accepted, ProviderId: messageId);
                    }
                    catch (Exception) { /* The HTTP success status is definitive. */ }
                }
                return true;
            }

            Outcome = new((int)response.StatusCode switch
            {
                401 or 403 => Disposition.Pause,
                408 or 502 or 504 => Disposition.Ambiguous,
                429 or >= 500 => Disposition.Retry,
                _ => Disposition.Permanent
            }, response.Headers.RetryAfter);
            logger.LogWarning("Mailgun declined an account email with HTTP status {StatusCode}.", (int)response.StatusCode);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException)
        {
            if (exception is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError })
                Outcome = new(Disposition.Retry);
            logger.LogWarning("Mailgun account email delivery failed.");
        }
        return false;
    }
}
