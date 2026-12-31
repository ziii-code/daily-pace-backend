using System.Data;
using Microsoft.EntityFrameworkCore;
using Pace.Application.Accounts;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

internal sealed class EmailVerificationStore(PaceDbContext context) : IEmailVerificationStore
{
    public async Task<bool> UpdateAccountAsync(string normalizedEmail, DateTime since,
        Func<User, List<EmailVerificationCode>, bool> update, CancellationToken cancellationToken)
    {
        await using var transaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null;
        var users = await context.Users.FromSqlInterpolated(
            $"SELECT * FROM `Users` WHERE `NormalizedEmail` = {normalizedEmail} FOR UPDATE").ToListAsync(cancellationToken);
        var user = users.SingleOrDefault();
        if (user is null || !user.IsActive || user.IsEmailVerified)
        {
            return false;
        }

        var challenges = await context.EmailVerificationCodes
            .Where(challenge => challenge.UserId == user.Id && challenge.CreatedAt >= since)
            .ToListAsync(cancellationToken);
        var existingCount = challenges.Count;
        var result = update(user, challenges);
        context.EmailVerificationCodes.AddRange(challenges.Skip(existingCount));
        await context.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
