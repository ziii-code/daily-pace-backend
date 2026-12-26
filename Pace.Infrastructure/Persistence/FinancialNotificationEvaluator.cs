using Microsoft.EntityFrameworkCore;
using Pace.Application.Budgets;
using Pace.Application.Calendar;
using Pace.Application.Dashboard;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

internal sealed class FinancialNotificationEvaluator(PaceDbContext db, ISpendingPlanStore plans,
    UserCalendar calendar) : IFinancialNotificationEvaluator
{
    public async Task<int> EvaluateAsync(Guid owner, DateTimeOffset now, CancellationToken token)
    {
        // Flush soft deletes and other pending writes before querying the plan. The account
        // lock commits changes, inbox rows and the next check together.
        await db.SaveChangesAsync(token);
        var prefs = await db.UserPreferences.FindAsync([owner], token);
        if (prefs is null || !prefs.NotificationsEnabled)
            return 0;

        var today = calendar.LocalDateAt(now, prefs.Timezone);
        prefs.ScheduleFinancialCheck(calendar.LocalDay(today, prefs.Timezone).EndExclusive);
        var plan = await plans.RangeAsync(owner, today, today, token);
        var allowance = AllowanceCalculator.Calculate(plan, today, today, prefs.Currency)[0];
        var settings = prefs.GetNotifications();
        DashboardStreak? streak = null;
        if (settings.Allows(SpendingNotification.SpendingStreakReminder))
            streak = FinancialProgress.Streak(await FinancialActivityStore.TrackedDatesAsync(db, owner, today, token), today);

        var candidates = FinancialNotificationRules.Evaluate(owner, now.UtcDateTime, today, settings,
            plan, allowance, streak);

        var keys = candidates.Select(row => row.EventKey).ToArray();
        if (keys.Length == 0)
            return 0;

        var existing = await db.FinancialNotifications.Where(row => row.UserId == owner && keys.Contains(row.EventKey))
            .Select(row => row.EventKey).ToListAsync(token);
        var unseen = candidates.Where(row => !existing.Contains(row.EventKey, StringComparer.Ordinal)).ToArray();
        db.FinancialNotifications.AddRange(unseen);
        return unseen.Length;
    }
}
