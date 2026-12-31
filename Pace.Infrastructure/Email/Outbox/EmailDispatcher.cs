using System.Data;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pace.Application.Accounts;
using Pace.Infrastructure.Persistence;

namespace Pace.Infrastructure.Email.Outbox;

internal sealed class EmailDispatcher(PaceDbContext db, EmailProtection protection, EmailOptions options,
    TimeProvider clock, IEmailTransport transport, EmailVerificationService verification, PasswordResetService recovery,
    ILogger<EmailDispatcher> logger)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    internal async Task ExpireAsync<T>(Guid id, CancellationToken ct) where T : EmailWork
    {
        var now = Now;
        if (await db.Set<T>().AnyAsync(x => x.Id == id && x.ExpiresAt <= now, ct))
            await ProcessAsync<T>(id, ct);
    }

    public async Task ProcessAsync<T>(Guid id, CancellationToken ct) where T : EmailWork
    {
        var lease = Guid.NewGuid();
        var now = Now;
        var until = now.AddSeconds(options.LeaseSeconds);
        var ready = db.Set<T>().Where(x => x.Id == id && x.CompletedAt == null && x.AvailableAt <= now);
        // Sending is a durable point of no return. Reaping a lost send must never resubmit it.
        if (await ready.Where(x => x.Status == WorkState.Sending && x.LeaseExpiresAt <= now).AnyAsync(ct))
        {
            await CompleteAsync<T>(id, null, new(Disposition.Ambiguous), "lost-receipt", ct);
            return;
        }
        if (await ready.Where(x => x.Status == WorkState.Pending ||
                (x.Status == WorkState.Leased && x.LeaseExpiresAt <= now))
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, WorkState.Leased)
                .SetProperty(x => x.LeaseId, lease).SetProperty(x => x.LeaseExpiresAt, until)
                .SetProperty(x => x.AvailableAt, until).SetProperty(x => x.Attempts, x => x.Attempts + 1), ct) != 1)
            return;

        var sending = false;
        SendResult outcome;
        string? reason = null;
        try
        {
            var row = await db.Set<T>().AsNoTracking().SingleAsync(x => x.Id == id, ct);
            if (row.LeaseId != lease) return;
            if (row.Attempts > options.MaxAttempts || row.ExpiresAt <= Now)
            {
                await CompleteAsync<T>(id, lease, new(Disposition.Permanent),
                    row.ExpiresAt <= Now ? "suppressed" : "exhausted", ct);
                return;
            }
            var payload = protection.Open(row);
            if (row is EmailRequest request)
            {
                await IssueAsync(request, payload.Email, lease, ct);
                return;
            }

            var mail = (OutgoingEmail)(EmailWork)row;
            now = Now;
            until = now.AddSeconds(options.LeaseSeconds);
            var minimum = mail.ChallengeId == null ? now : now.AddSeconds(30);
            if (mail.ExpiresAt < minimum)
            {
                await CompleteAsync<T>(id, lease, new(Disposition.Permanent), "suppressed", ct);
                return;
            }
            if (await db.Set<T>().Where(x => x.Id == id && x.LeaseId == lease &&
                x.Status == WorkState.Leased && x.LeaseExpiresAt > now)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, WorkState.Sending)
                    .SetProperty(x => x.AvailableAt, until).SetProperty(x => x.LeaseExpiresAt, until), ct) != 1)
                return;
            // Recheck eligibility after the fenced transition, immediately before HTTP.
            if (!await CurrentAsync(mail, payload, ct) || Now >= until.AddSeconds(-10) ||
                Now >= mail.ExpiresAt || (mail.ChallengeId != null && mail.ExpiresAt < Now.AddSeconds(30)))
            {
                await CompleteAsync<T>(id, lease, new(Disposition.Permanent), "suppressed", ct);
                return;
            }
            sending = true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            outcome = await transport.SendAsync(mail, payload, timeout.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (CryptographicException) when (!sending)
        {
            outcome = new(Disposition.Permanent);
            reason = "invalid-envelope";
        }
        catch (Exception ex)
        {
            outcome = new(sending ? Disposition.Ambiguous : Disposition.Retry);
            reason = ex switch
            {
                MissingEmailKeyException => "missing-key",
                EmailCapacityException => "capacity",
                _ => sending ? "lost-receipt" : "processing"
            };
        }
        await CompleteAsync<T>(id, lease, outcome, reason, ct);
    }

    private async Task IssueAsync(EmailRequest request, string email, Guid lease, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // Lock and fence this intake before acquiring the account lock. Issuance, enqueue
        // and removal from the active intake count all commit or roll back together.
        var now = Now;
        if (await db.Set<EmailRequest>().Where(x => x.Id == request.Id && x.LeaseId == lease &&
                x.LeaseExpiresAt > now && x.ExpiresAt > now && x.Status == WorkState.Leased)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.CompletedAt, now)
                .SetProperty(x => x.Status, WorkState.Accepted).SetProperty(x => x.Ciphertext, (byte[]?)null)
                .SetProperty(x => x.Nonce, (byte[]?)null).SetProperty(x => x.Tag, (byte[]?)null)
                .SetProperty(x => x.KeyId, (string?)null).SetProperty(x => x.LeaseId, (Guid?)null)
                .SetProperty(x => x.LeaseExpiresAt, (DateTime?)null), ct) != 1) return;
        // Match reconciliation lock order: intake counter before delivery counter.
        await EmailQuota.ReleaseAsync(db, (int)request.Purpose, ct);
        if (request.Purpose == EmailPurpose.Verification)
            await verification.IssueAsync(email, true, ct);
        else
            await recovery.IssueAsync(email, ct);
        if (Now >= request.ExpiresAt) throw new TimeoutException();
        await tx.CommitAsync(ct);
    }

    private async Task<bool> CurrentAsync(OutgoingEmail mail, EmailPayload payload, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == mail.UserId, ct);
        if (user == null || !user.IsActive || user.Email != payload.Email) return false;
        if (mail.Purpose == EmailPurpose.PasswordChanged) return true;
        if (mail.Purpose == EmailPurpose.Verification)
        {
            var code = await db.EmailVerificationCodes.AsNoTracking()
                .SingleOrDefaultAsync(x => x.UserId == mail.UserId && x.Id == mail.ChallengeId, ct);
            return !user.IsEmailVerified && code != null && code.IsUsable(Now);
        }
        var reset = await db.PasswordResetChallenges.AsNoTracking()
            .SingleOrDefaultAsync(x => x.UserId == mail.UserId && x.Id == mail.ChallengeId, ct);
        return user.IsEmailVerified && reset != null && reset.CanVerifyCode(Now);
    }

    internal static DateTime Next(DateTime now, int attempt, SendResult result, DateTime expires)
    {
        var delay = 15 * (1 << Math.Clamp(attempt - 1, 0, 3));
        var next = now.AddSeconds(delay * (1 + Random.Shared.NextDouble() * .2));
        if (result.RetryAfter?.Delta is { } delta && delta > next - now)
            return delta >= expires - now ? expires : now + delta;
        if (result.RetryAfter?.Date is { } date && date.UtcDateTime > next)
            next = date.UtcDateTime;
        return next;
    }

    private async Task CompleteAsync<T>(Guid id, Guid? lease, SendResult result, string? reason, CancellationToken ct)
        where T : EmailWork
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var now = Now;
        var row = await db.Set<T>().SingleOrDefaultAsync(x => x.Id == id && x.CompletedAt == null, ct);
        if (row == null || (lease.HasValue ? row.LeaseId != lease :
            row.Status != WorkState.Sending || row.LeaseExpiresAt > now)) return;

        // A conditional write takes the lock and rejects a stale snapshot before accounting.
        if (await db.Set<T>().Where(x => x.Id == id && x.LeaseId == row.LeaseId && x.Status == row.Status)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.LeaseId, (Guid?)null), ct) != 1) return;
        if (result.Kind == Disposition.Pause)
        {
            var pause = now.AddMinutes(1);
            await db.Set<EmailCapacity>().Where(x => x.Id == EmailCapacity.Deliveries)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.PausedUntil, pause), ct);
            logger.LogError("Email provider rejected credentials. Dispatch paused.");
        }
        var next = Next(now, row.Attempts, result, row.ExpiresAt);
        if (result.Kind == Disposition.Pause && next < now.AddMinutes(1)) next = now.AddMinutes(1);
        var cutoff = row is OutgoingEmail { ChallengeId: not null } ? row.ExpiresAt.AddSeconds(-30) : row.ExpiresAt;
        if (result.Kind is Disposition.Retry or Disposition.Pause && row.Attempts < options.MaxAttempts && next < cutoff)
        {
            row.Status = WorkState.Pending;
            row.AvailableAt = next;
            row.LeaseId = null;
            row.LeaseExpiresAt = null;
            row.LastFailureCode = reason ?? result.Kind.ToString();
        }
        else
        {
            var status = result.Kind switch
            {
                Disposition.Accepted => WorkState.Accepted,
                Disposition.Ambiguous => WorkState.Ambiguous,
                _ when reason == "suppressed" => WorkState.Suppressed,
                _ => WorkState.Failed
            };
            if (row is OutgoingEmail mail) mail.ProviderMessageId = result.ProviderId;
            row.Finish(status, now, status == WorkState.Accepted ? null : reason ?? result.Kind.ToString());
            await EmailQuota.ReleaseAsync(db, row is EmailRequest ? (int)row.Purpose : EmailCapacity.Deliveries, ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        logger.Log(row.Status is WorkState.Failed or WorkState.Ambiguous ? LogLevel.Warning : LogLevel.Information,
            "Email work status {Status} category {Category} attempt {Attempt}", row.Status, row.LastFailureCode, row.Attempts);
    }
}
