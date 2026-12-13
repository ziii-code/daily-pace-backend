using Microsoft.EntityFrameworkCore;
using Pace.Application.Accounts;
using Pace.Application.Budgets;
using Pace.Application.Calendar;
using Pace.Application.Dashboard;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

internal sealed class FinancialActivityStore(PaceDbContext db, ISessionStore sessions, ISpendingPlanStore plans,
    UserCalendar calendar, TimeProvider clock) : IFinancialActivityStore
{
    public static async Task<HashSet<DateOnly>> TrackedDatesAsync(PaceDbContext db, Guid owner, DateOnly through,
        CancellationToken token)
    {
        var expenseDates = await db.Expenses.AsNoTracking()
            .Where(row => row.UserId == owner && row.DeletedAt == null && row.ExpenseDate <= through)
            .Select(row => row.ExpenseDate).Distinct().ToListAsync(token);
        var confirmations = await db.NoSpendDays.AsNoTracking().Where(row => row.UserId == owner && row.Date <= through)
            .Select(row => row.Date).ToListAsync(token);
        return expenseDates.Concat(confirmations).ToHashSet();
    }

    public Task<FinancialActivityResult<NoSpendConfirmation>> ConfirmAsync(Guid owner, Guid session,
        CancellationToken token) => LockedAsync<NoSpendConfirmation>(owner, session, async now =>
    {
        var (_, timezone) = await plans.PreferencesAsync(owner, token);
        var today = calendar.LocalDateAt(now, timezone);
        if (await db.Expenses.AnyAsync(row => row.UserId == owner && row.ExpenseDate == today && row.DeletedAt == null, token))
            return new(FinancialActivityStatus.ExpenseExists);

        var days = await TrackedDatesAsync(db, owner, today, token);
        if (days.Add(today))
        {
            db.NoSpendDays.Add(new(owner, today, now.UtcDateTime));
            await db.SaveChangesAsync(token);
        }

        return new(FinancialActivityStatus.Ok, new(today, FinancialProgress.Streak(days, today)!));
    }, token);

    public Task<FinancialActivityResult<FinancialNotificationPage>> ListAsync(Guid owner, Guid session, int page,
        int pageSize, bool unreadOnly, CancellationToken token) => plans.InSnapshotAsync<FinancialActivityResult<FinancialNotificationPage>>(async () =>
    {
        if (await sessions.FindEligibleProfileAsync(owner, session, clock.GetUtcNow().UtcDateTime, token) is null)
            return new(FinancialActivityStatus.Unauthorized);

        var query = db.FinancialNotifications.AsNoTracking().Where(row => row.UserId == owner);
        if (unreadOnly)
            query = query.Where(row => row.ReadAt == null);

        var items = await query.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .Skip((page - 1) * pageSize).Take(pageSize + 1)
            .Select(row => new FinancialNotificationItem(row.Id, row.Kind, row.PeriodDate, row.Currency, row.Milestone,
                DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc),
                row.ReadAt == null ? null : DateTime.SpecifyKind(row.ReadAt.Value, DateTimeKind.Utc))).ToListAsync(token);
        return new(FinancialActivityStatus.Ok, new(items.Take(pageSize).ToArray(), page, pageSize, items.Count > pageSize));
    }, token);

    public Task<FinancialActivityResult<bool>> MarkReadAsync(Guid owner, Guid session, Guid id, CancellationToken token) =>
        LockedAsync<bool>(owner, session, async now =>
        {
            var item = await db.FinancialNotifications.SingleOrDefaultAsync(row => row.UserId == owner && row.Id == id, token);
            if (item is null)
                return new(FinancialActivityStatus.Missing);

            item.MarkRead(now.UtcDateTime);
            await db.SaveChangesAsync(token);
            return new(FinancialActivityStatus.Ok, true);
        }, token);

    public Task<FinancialActivityResult<NotificationSync>> SyncAsync(Guid owner, Guid session, CancellationToken token) =>
        LockedAsync<NotificationSync>(owner, session, async now =>
        {
            var prefs = await db.UserPreferences.AsNoTracking().SingleOrDefaultAsync(row => row.UserId == owner, token);
            if (prefs is null || !prefs.NotificationsEnabled)
                return new(FinancialActivityStatus.Ok, new(0));

            var today = calendar.LocalDateAt(now, prefs.Timezone);
            var plan = await plans.RangeAsync(owner, today, today, token);
            var allowance = AllowanceCalculator.Calculate(plan, today, today, prefs.Currency)[0];
            var settings = prefs.GetNotifications();
            DashboardStreak? streak = null;
            if (settings.Allows(SpendingNotification.SpendingStreakReminder))
                streak = FinancialProgress.Streak(await TrackedDatesAsync(db, owner, today, token), today);

            var candidates = FinancialNotificationRules.Evaluate(owner, now.UtcDateTime, today, settings,
                plan, allowance, streak);

            var keys = candidates.Select(row => row.EventKey).ToArray();
            if (keys.Length == 0)
                return new(FinancialActivityStatus.Ok, new(0));

            var existing = await db.FinancialNotifications.Where(row => row.UserId == owner && keys.Contains(row.EventKey))
                .Select(row => row.EventKey).ToListAsync(token);
            var unseen = candidates.Where(row => !existing.Contains(row.EventKey, StringComparer.Ordinal)).ToArray();
            db.FinancialNotifications.AddRange(unseen);
            await db.SaveChangesAsync(token);
            return new(FinancialActivityStatus.Ok, new(unseen.Length));
        }, token);

    private async Task<FinancialActivityResult<T>> LockedAsync<T>(Guid owner, Guid session,
        Func<DateTimeOffset, Task<FinancialActivityResult<T>>> action, CancellationToken token) =>
        await sessions.WithAccountLockAsync<FinancialActivityResult<T>>(owner, async _ =>
        {
            var now = clock.GetUtcNow();
            if (await sessions.FindEligibleProfileAsync(owner, session, now.UtcDateTime, token) is null)
                return new(FinancialActivityStatus.Unauthorized);

            return await action(now);
        }, token) ?? new(FinancialActivityStatus.Unauthorized);
}
