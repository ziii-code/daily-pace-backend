using System.Threading.Channels;
using Pace.Application.Accounts;

namespace Pace.Api;

public sealed class VerificationResendQueue(IServiceScopeFactory scopes, ILogger<VerificationResendQueue> logger)
    : BackgroundService
{
    private readonly Channel<string> requests = Channel.CreateBounded<string>(
        new BoundedChannelOptions(128) { SingleReader = true });

    public bool TryEnqueue(string email) => requests.Writer.TryWrite(email);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var email in requests.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var verification = scope.ServiceProvider.GetRequiredService<EmailVerificationService>();
                await verification.IssueAsync(email, isResend: true, stoppingToken);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("A verification resend request could not be processed.");
            }
        }
    }
}
