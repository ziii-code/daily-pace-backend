using Microsoft.EntityFrameworkCore;
using Pace.Application.Accounts;
using Pace.Application.Dashboard;
using Pace.Application.Calendar;

namespace Pace.Infrastructure.Persistence;

public sealed class FinancialNotificationSchedule(PaceDbContext db, ISessionStore sessions,
    IFinancialNotificationEvaluator evaluator, TimeProvider clock, UserCalendar calendar)
{
    public const int BatchSize = 64;

    public Task<List<Guid>> DueAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return (from prefs in db.UserPreferences
                join user in db.Users on prefs.UserId equals user.Id
                where user.IsActive && user.IsEmailVerified &&
                    (prefs.NotificationsEnabled || (prefs.PersonalRemindersEnabled &&
                        db.PersonalReminders.Any(r => r.UserId == prefs.UserId && r.CompletedAt == null))) &&
                    (prefs.NextFinancialCheckUtc == null || prefs.NextFinancialCheckUtc <= now)
                orderby prefs.NextFinancialCheckUtc, prefs.UserId
                select prefs.UserId).Take(BatchSize).ToListAsync(token);
    }

    public async Task<bool> RunDueAsync(Guid owner, CancellationToken token)
    {
        // A request or another worker may have advanced the schedule since discovery.
        var result = await sessions.WithAccountLockAsync<NotificationSync>(owner, async user =>
        {
            if (!user.IsActive || !user.IsEmailVerified)
                return null;

            var prefs = await db.UserPreferences.FindAsync([owner], token);
            var now = clock.GetUtcNow();
            if (prefs is null || prefs.NextFinancialCheckUtc > now.UtcDateTime)
                return null;

            var created = 0;
            if (prefs.NotificationsEnabled)
            {
                created = await evaluator.EvaluateAsync(owner, now, token);
                created += await new ScheduledNotifications(db, calendar).GenerateAsync(prefs, now, token);
            }
            else
            {
                if (!prefs.PersonalRemindersEnabled ||
                    !await db.PersonalReminders.AnyAsync(r => r.UserId == owner && r.CompletedAt == null, token))
                    return null;
                prefs.ScheduleFinancialCheck(now.AddDays(1));
            }
            created += await new PersonalReminderSchedule(db, calendar).GenerateAsync(prefs, now, token);
            return new(created);
        }, token);
        return result is not null;
    }

    public Task RetryLaterAsync(Guid owner, CancellationToken token)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return db.UserPreferences.Where(p => p.UserId == owner && (p.NotificationsEnabled || p.PersonalRemindersEnabled) &&
                (p.NextFinancialCheckUtc == null || p.NextFinancialCheckUtc <= now))
            .ExecuteUpdateAsync(update => update.SetProperty(p => p.NextFinancialCheckUtc, now.AddMinutes(5)), token);
    }
}
