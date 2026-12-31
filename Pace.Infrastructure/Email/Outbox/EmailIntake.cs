using System.Data;
using Microsoft.EntityFrameworkCore;
using Pace.Application.Accounts;
using Pace.Domain.Entities;
using Pace.Infrastructure.Persistence;

namespace Pace.Infrastructure.Email.Outbox;

internal static class EmailQuota
{
    public static async Task<bool> ReserveAsync(PaceDbContext db, int id, int count, int limit, CancellationToken ct) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE EmailCapacityCounters SET Active = Active + {count}
            WHERE Id = {id} AND Active + {count} <= {limit}
            """, ct) == 1;

    public static async Task ReleaseAsync(PaceDbContext db, int id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE EmailCapacityCounters SET Active = GREATEST(Active - 1, 0) WHERE Id = {id}
            """, ct);
    }
}

internal sealed class TransactionalEmail(PaceDbContext db, EmailProtection protection) : ITransactionalEmail
{
    public void Stage(User user, EmailPurpose purpose, Guid? challengeId, string? code, DateTime now)
    {
        var row = new OutgoingEmail
        {
            Purpose = purpose, CreatedAt = now, AvailableAt = now, UserId = user.Id,
            ExpiresAt = code == null ? now.AddDays(1) : now.AddMinutes(10),
            ChallengeId = challengeId, DeduplicationKey = challengeId ?? Guid.NewGuid()
        };
        protection.Seal(row, new EmailPayload(user.Email, user.DisplayName, code));
        db.Add(row);
    }
}

internal sealed class EmailIntake(PaceDbContext db, EmailProtection protection, EmailOptions options,
    TimeProvider clock, RegistrationService registration, EmailVerificationService verification) : IEmailIntake
{
    public async Task<bool> EnqueueAsync(EmailPurpose purpose, string email, CancellationToken token)
    {
        if (purpose is not (EmailPurpose.Verification or EmailPurpose.Recovery))
            throw new ArgumentOutOfRangeException(nameof(purpose));
        var now = clock.GetUtcNow().UtcDateTime;
        var request = new EmailRequest
        {
            Purpose = purpose, CreatedAt = now, AvailableAt = now, ExpiresAt = now.AddMinutes(2)
        };
        protection.Seal(request, new EmailPayload(User.NormalizeEmail(email)));
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        if (!await EmailQuota.ReserveAsync(db, (int)purpose, 1, options.MaxPendingPerPurpose, token)) return false;
        db.Add(request);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return true;
    }

    public async Task<RegistrationResult> RegisterAsync(RegistrationRequest request, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var result = await registration.RegisterAsync(request, token);
        if (result.Account is { } account)
        {
            await verification.IssueAsync(account.Email, false, token);
            if (!db.ChangeTracker.Entries<OutgoingEmail>().Any(x => x.Entity.UserId == account.Id))
                throw new EmailCapacityException();
            await tx.CommitAsync(token);
        }
        return result;
    }
}
