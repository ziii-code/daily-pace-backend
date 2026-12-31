using Pace.Application.Accounts;

namespace Pace.Tests;

internal sealed class TestEmailIntake : IEmailIntake
{
    private readonly int[] counts = new int[3];
    public Task<bool> EnqueueAsync(EmailPurpose purpose, string email, CancellationToken token) =>
        Task.FromResult(Interlocked.Increment(ref counts[(int)purpose]) <= 128);
    public Task<RegistrationResult> RegisterAsync(RegistrationRequest request, CancellationToken token) =>
        throw new NotSupportedException();
}
