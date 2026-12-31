using Pace.Application.Accounts;

namespace Pace.Api.Authentication;

public sealed class LoginThrottle(TimeProvider clock) : CredentialThrottle(clock, accountLimit: 8, addressLimit: 30);

public sealed class PasswordChangeThrottle(TimeProvider clock) : CredentialThrottle(clock, accountLimit: 5, addressLimit: 20);

public abstract class CredentialThrottle(TimeProvider clock, int accountLimit, int addressLimit)
{
    private readonly AttemptWindow addresses = new(clock, capacity: 8192, limit: addressLimit);
    private readonly AttemptWindow accounts = new(clock, capacity: 16384, limit: accountLimit);

    private readonly Lock gate = new();

    public bool TryAcquire(string address, string accountKey) => TryAcquire(address, accountKey, out _);

    public bool TryAcquire(string address, string accountKey, out int retrySeconds)
    {
        // Never retain email addresses. Check both budgets before charging either.
        var key = Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(
            secret, System.Text.Encoding.UTF8.GetBytes(accountKey)));
        lock (gate)
        {
            var now = clock.GetTimestamp();
            retrySeconds = Math.Max(accounts.Delay(key, now), addresses.Delay(address, now));
            if (retrySeconds > 0) return false;
            accounts.Charge(key, now);
            addresses.Charge(address, now);
            return true;
        }
    }

    private readonly byte[] secret = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

    private sealed class AttemptWindow(TimeProvider clock, int capacity, int limit)
    {
        private static readonly TimeSpan Duration = TimeSpan.FromMinutes(1);
        private readonly Dictionary<string, (long Started, int Count)> entries = new(StringComparer.Ordinal);
        // Fixed windows expire in insertion order. Only admitted keys occupy space.
        private readonly Queue<string> starts = new();

        public int Delay(string key, long now)
        {
            while (starts.TryPeek(out var first) && clock.GetElapsedTime(entries[first].Started, now) >= Duration)
                entries.Remove(starts.Dequeue());

            if (entries.TryGetValue(key, out var entry))
                return entry.Count < limit ? 0 : Remaining(entry.Started);
            return entries.Count < capacity ? 0 : Remaining(entries[starts.Peek()].Started);

            int Remaining(long start) =>
                Math.Max(1, (int)Math.Ceiling((Duration - clock.GetElapsedTime(start, now)).TotalSeconds));
        }

        public void Charge(string key, long now)
        {
            if (entries.TryGetValue(key, out var entry))
                entries[key] = (entry.Started, entry.Count + 1);
            else
            {
                entries.Add(key, (now, 1));
                starts.Enqueue(key);
            }
        }
    }
}

internal sealed class LocalCredentialBudget(LoginThrottle login, PasswordChangeThrottle change) : ICredentialBudget
{
    public Task<int> AcquireAsync(CredentialAction action, string address, string account, CancellationToken token)
    {
        CredentialThrottle throttle = action switch
        {
            CredentialAction.Login => login,
            CredentialAction.PasswordChange => change,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        throttle.TryAcquire(address, account, out var seconds);
        return Task.FromResult(seconds);
    }
}
