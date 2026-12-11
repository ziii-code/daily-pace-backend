using Microsoft.EntityFrameworkCore;
using Pace.Application.Accounts;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

internal sealed class PasswordResetStore(PaceDbContext database) : IPasswordResetStore
{
    public Task<Guid?> FindOwnerAsync(Guid challengeId, CancellationToken cancellationToken) =>
        database.PasswordResetChallenges.Where(item => item.Id == challengeId)
            .Select(item => (Guid?)item.UserId).SingleOrDefaultAsync(cancellationToken);

    public Task<PasswordResetChallenge?> FindAsync(Guid userId, Guid challengeId, CancellationToken cancellationToken) =>
        database.PasswordResetChallenges.SingleOrDefaultAsync(item => item.UserId == userId && item.Id == challengeId,
            cancellationToken);

    public Task<List<PasswordResetChallenge>> RecentAsync(Guid userId, DateTime since, CancellationToken cancellationToken) =>
        database.PasswordResetChallenges.Where(item => item.UserId == userId && item.CreatedAt > since)
            .ToListAsync(cancellationToken);

    public Task<int> CountAttemptsAsync(Guid userId, DateTime since, CancellationToken cancellationToken) =>
        database.PasswordResetAttempts.CountAsync(item => item.UserId == userId && item.CreatedAt > since, cancellationToken);

    public void Add(PasswordResetChallenge challenge) => database.PasswordResetChallenges.Add(challenge);
    public void Add(PasswordResetAttempt attempt) => database.PasswordResetAttempts.Add(attempt);
}
