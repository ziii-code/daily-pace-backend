using System.Data;
using Microsoft.EntityFrameworkCore;
using Pace.Application.Accounts;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

internal sealed class SessionStore(PaceDbContext db) : ISessionStore, IBrowserSessionStore
{
    public Task<Guid?> FindOwnerAsync(byte[] digest, CancellationToken cancellationToken) =>
        (from token in db.RefreshTokens
         join session in db.UserSessions on token.SessionId equals session.Id
         where token.TokenHash == digest
         select (Guid?)session.UserId).SingleOrDefaultAsync(cancellationToken);

    public async Task<T?> WithAccountLockAsync<T>(Guid userId, Func<User, Task<T?>> operation,
        CancellationToken cancellationToken) where T : class
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null;
        try
        {
            var users = await db.Users.FromSqlInterpolated(
                $"SELECT * FROM `Users` WHERE `Id` = {userId} FOR UPDATE").ToListAsync(cancellationToken);
            var user = users.SingleOrDefault();
            if (user is null)
            {
                return null;
            }

            var result = await operation(user);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return result;
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task<(UserSession Session, RefreshToken Token)?> FindTrackedAsync(
        Guid userId, byte[] digest, CancellationToken cancellationToken)
    {
        var pair = await (from token in db.RefreshTokens
                          join session in db.UserSessions on token.SessionId equals session.Id
                          where session.UserId == userId && token.TokenHash == digest
                          select new { Session = session, Token = token }).SingleOrDefaultAsync(cancellationToken);
        return pair is null ? null : (pair.Session, pair.Token);
    }

    public void Add(UserSession session) => db.UserSessions.Add(session);
    public void Add(RefreshToken token) => db.RefreshTokens.Add(token);

    public async Task RevokeAsync(Guid userId, Guid? sessionId, DateTime now, string reason,
        CancellationToken cancellationToken)
    {
        // The account lock is already held, including when the family has many consumed tokens.
        var allSessions = sessionId is null;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE RefreshTokens t JOIN UserSessions s ON t.SessionId = s.Id
            SET t.RevokedAt = {now}
            WHERE s.UserId = {userId} AND ({allSessions} OR s.Id = {sessionId})
              AND s.RevokedAt IS NULL AND t.RevokedAt IS NULL
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE UserSessions SET RevokedAt = {now}, RevocationReason = {reason}
            WHERE UserId = {userId} AND ({allSessions} OR Id = {sessionId}) AND RevokedAt IS NULL
            """, cancellationToken);
    }

    private IQueryable<BrowserSessionIdentity> EligibleSessions(IQueryable<UserSession> sessions, DateTime now) =>
        from session in sessions
         join user in db.Users on session.UserId equals user.Id
         where session.RevokedAt == null &&
             session.ExpiresAt > now && user.IsActive && user.IsEmailVerified
         select new BrowserSessionIdentity(session.Id, new AccountProfile(user.Id, user.FirstName, user.LastName, user.Nickname,
             user.Nickname ?? user.FirstName, user.Email, user.IsEmailVerified,
             user.ProfilePictureId == null ? null : AccountProfile.PictureUrl), session.ExpiresAt);

    public Task<AccountProfile?> FindEligibleProfileAsync(Guid userId, Guid sessionId, DateTime now,
        CancellationToken cancellationToken) =>
        EligibleSessions(db.UserSessions.Where(session => session.Id == sessionId && session.UserId == userId), now)
            .Select(row => row.Profile).SingleOrDefaultAsync(cancellationToken);

    public Task<BrowserSessionIdentity?> FindAsync(byte[] digest, DateTime now, CancellationToken cancellationToken) =>
        EligibleSessions(db.UserSessions.Where(session => session.BrowserCredentialHash == digest), now)
            .SingleOrDefaultAsync(cancellationToken);
}
