namespace Pace.Api.Authentication;

public sealed class LoginThrottle(TimeProvider clock) : CredentialThrottle(clock, accountLimit: 8, addressLimit: 30);

public sealed class PasswordChangeThrottle(TimeProvider clock) : CredentialThrottle(clock, accountLimit: 5, addressLimit: 20);

public abstract class CredentialThrottle(TimeProvider clock, int accountLimit, int addressLimit)
{
    private readonly AttemptWindow addresses = new(clock, capacity: 8192, limit: addressLimit);
    private readonly AttemptWindow accounts = new(clock, capacity: 16384, limit: accountLimit);

    public bool TryAcquire(string address, string accountKey) =>
        addresses.TryAcquire(address) && accounts.TryAcquire(accountKey);

    private sealed class AttemptWindow(TimeProvider clock, int capacity, int limit)
    {
        private static readonly TimeSpan Duration = TimeSpan.FromMinutes(1);
        private readonly Lock gate = new();
        private readonly Dictionary<string, (long Started, int Count)> entries = new(StringComparer.Ordinal);
        private long lastSweep = clock.GetTimestamp();

        public bool TryAcquire(string key)
        {
            lock (gate)
            {
                var now = clock.GetTimestamp();
                if (clock.GetElapsedTime(lastSweep, now) >= Duration)
                {
                    foreach (var expired in entries.Where(entry =>
                        clock.GetElapsedTime(entry.Value.Started, now) >= Duration).Select(entry => entry.Key).ToArray())
                    {
                        entries.Remove(expired);
                    }
                    lastSweep = now;
                }

                if (entries.TryGetValue(key, out var entry))
                {
                    if (clock.GetElapsedTime(entry.Started, now) >= Duration)
                    {
                        entries[key] = (now, 1);
                        return true;
                    }
                    if (entry.Count >= limit)
                    {
                        return false;
                    }
                    entries[key] = (entry.Started, entry.Count + 1);
                    return true;
                }

                if (entries.Count >= capacity)
                {
                    return false;
                }
                entries.Add(key, (now, 1));
                return true;
            }
        }
    }
}
