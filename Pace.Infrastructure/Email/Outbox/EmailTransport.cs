using System.Net.Http.Headers;
using Pace.Application.Accounts;

namespace Pace.Infrastructure.Email.Outbox;

internal enum Disposition { Accepted, Retry, Permanent, Ambiguous, Pause }
internal sealed record SendResult(Disposition Kind, RetryConditionHeaderValue? RetryAfter = null, string? ProviderId = null);

internal interface IEmailTransport
{
    Task<SendResult> SendAsync(OutgoingEmail row, EmailPayload payload, CancellationToken token);
}

internal sealed class EmailTransport(AccountEmailSender sender) : IEmailTransport
{
    public async Task<SendResult> SendAsync(OutgoingEmail row, EmailPayload payload, CancellationToken token)
    {
        if (sender is MailgunEmailSender mailgun) mailgun.CorrelationId = row.Id;
        var accepted = await (row.Purpose switch
        {
            EmailPurpose.Verification => sender.SendVerificationAsync(payload.Email, payload.Name!, payload.Code!, token),
            EmailPurpose.Recovery => sender.SendResetCodeAsync(payload.Email, payload.Name!, payload.Code!, token),
            EmailPurpose.PasswordChanged => sender.SendPasswordChangedAsync(payload.Email, payload.Name!, token),
            _ => throw new InvalidOperationException()
        });
        return sender is MailgunEmailSender provider ? provider.Outcome :
            new(accepted ? Disposition.Accepted : Disposition.Ambiguous);
    }
}
