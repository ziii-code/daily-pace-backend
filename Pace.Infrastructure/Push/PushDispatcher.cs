using Microsoft.EntityFrameworkCore;
using Pace.Application.Calendar;
using Pace.Application.Savings;
using Pace.Domain.Entities;
using Pace.Infrastructure.Persistence;

namespace Pace.Infrastructure.Push;

public sealed class PushDispatcher(PaceDbContext db, IPushSender sender, TimeProvider clock, UserCalendar calendar)
{
    public const int BatchSize = 32;

    public async Task<int> DrainAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await db.PushDevices.Where(d => d.ExpiresAt <= now).ExecuteDeleteAsync(token);
        var jobs = await db.PushDeliveries.AsNoTracking().Where(j => j.AvailableAt <= now)
            .OrderBy(j => j.AvailableAt).ThenBy(j => j.NotificationId).ThenBy(j => j.DeviceId)
            .Take(BatchSize).ToListAsync(token);
        foreach (var job in jobs)
            await DeliverAsync(job, token);
        return jobs.Count;
    }

    private async Task DeliverAsync(PushDelivery job, CancellationToken token)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var lease = Guid.NewGuid();
        var key = db.PushDeliveries.Where(j => j.DeviceId == job.DeviceId && j.NotificationId == job.NotificationId);
        // Atomically claim a short lease. A crashed worker leaves a recoverable job.
        var claimed = await key.Where(j => j.AvailableAt <= now && j.Attempts == job.Attempts)
            .ExecuteUpdateAsync(update => update.SetProperty(j => j.Lease, lease)
                .SetProperty(j => j.AvailableAt, now.AddMinutes(2))
                .SetProperty(j => j.Attempts, j => j.Attempts + 1), token);
        if (claimed == 0)
            return;

        var mine = key.Where(j => j.Lease == lease);
        var target = await (from j in mine.AsNoTracking()
            join d in db.PushDevices on j.DeviceId equals d.Id
            join n in db.FinancialNotifications on j.NotificationId equals n.Id
            join u in db.Users on d.UserId equals u.Id
            join p in db.UserPreferences on u.Id equals p.UserId
            where d.UserId == n.UserId && u.IsActive && u.IsEmailVerified && n.ReadAt == null &&
                (d.ExpiresAt == null || d.ExpiresAt > now)
            select new { Device = d, Item = n, Preferences = p }).SingleOrDefaultAsync(token);

        if (target is null || job.Attempts >= 6 || target.Item.CreatedAt < now.AddDays(-1) ||
            !Allowed(target.Item.Kind, target.Preferences) || !await CurrentAsync(target.Item, now, token))
        {
            await mine.ExecuteDeleteAsync(token);
            return;
        }

        PushResponse result;
        try
        {
            result = await sender.SendAsync(target.Device, target.Item, token);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // Transport errors can contain capability URLs. Never log their messages.
            result = new(PushResult.Retry);
        }

        if (result.Result == PushResult.Expired)
        {
            await db.PushDevices.Where(d => d.Id == job.DeviceId && d.UserId == target.Item.UserId)
                .ExecuteDeleteAsync(token);
        }
        else if (result.Result == PushResult.Retry && job.Attempts < 5)
        {
            var finished = clock.GetUtcNow();
            var retry = finished.UtcDateTime.AddMinutes(1 << job.Attempts);
            var expiry = target.Item.CreatedAt.AddDays(1);
            // Respect provider backoff in either HTTP format, bounded by job lifetime.
            if (result.RetryAfter?.Delta is { } delta)
            {
                var requested = delta >= expiry - finished.UtcDateTime ? expiry : finished.UtcDateTime + delta;
                if (requested > retry)
                    retry = requested;
            }
            else if (result.RetryAfter?.Date is { } date && date.UtcDateTime > retry)
                retry = date.UtcDateTime;
            if (retry >= expiry)
            {
                await mine.ExecuteDeleteAsync(token);
                return;
            }
            await mine.ExecuteUpdateAsync(update => update.SetProperty(j => j.AvailableAt, retry)
                .SetProperty(j => j.Lease, (Guid?)null), token);
        }
        else
            await mine.ExecuteDeleteAsync(token);
    }

    private async Task<bool> CurrentAsync(FinancialNotification item, DateTime now, CancellationToken token)
    {
        if (item.ReminderId is { } id)
        {
            var row = await db.PersonalReminders.AsNoTracking().SingleOrDefaultAsync(r =>
                r.Id == id && r.UserId == item.UserId && r.CompletedAt == null, token);
            if (row is null || !item.EventKey.EndsWith(row.OccurrenceId.ToString("N"), StringComparison.Ordinal))
                return false;
            var due = calendar.LocalTimeAt(row.Occurrence, row.LocalTime, row.Timezone);
            return item.Kind == "personal_overdue" ? due.UtcDateTime <= now :
                due.UtcDateTime > now && due.UtcDateTime.AddMinutes(-row.LeadMinutes) <= now;
        }
        if (item.SavingsPlanId is { } planId && item.Kind is "savings_reminder" or "savings_partial" or "savings_missed")
        {
            var plan = await db.SavingsPlans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == planId &&
                p.UserId == item.UserId && p.CompletedOn == null, token);
            if (plan is null || SavingsSchedule.PeriodAt(plan, item.PeriodDate) is not { } period)
                return false;
            if (item.Kind == "savings_reminder")
            {
                var zone = await db.UserPreferences.Where(p => p.UserId == item.UserId)
                    .Select(p => p.Timezone).SingleAsync(token);
                var utc = new DateTimeOffset(DateTime.SpecifyKind(now, DateTimeKind.Utc));
                if (calendar.LocalDateAt(utc, zone) != period.End ||
                    calendar.LocalTimeAt(period.End, plan.ReminderTime, zone) > utc)
                    return false;
            }
            var sum = await db.SavingsContributions.Where(c => c.UserId == item.UserId && c.PlanId == planId &&
                c.ContributionDate >= period.Start && c.ContributionDate <= period.End).SumAsync(c => c.Amount, token);
            return sum == 0 || (item.Kind != "savings_missed" && sum < plan.ExpectedContributionAmount);
        }
        return true;
    }

    private static bool Allowed(string kind, UserPreferences p)
    {
        var settings = p.GetNotifications();
        if (kind == "personal_upcoming")
            return settings.Allows(PersonalReminderAlert.Upcoming);
        if (kind == "personal_overdue")
            return settings.Allows(PersonalReminderAlert.Overdue);
        if (!p.NotificationsEnabled)
            return false;

        var s = p.Schedule ?? new();
        return kind switch
        {
            "income_reminder" => s.IncomeReminder,
            "expense_reminder" => p.DailySpendingReminder && s.ExpenseReminder,
            "financial_check_in" => s.FinancialCheckIn,
            "end_of_day_summary" => p.EndOfDaySummary,
            "weekly_summary" => p.WeeklySpendingReport,
            "savings_reminder" => p.SavingsGoalReminder && s.SavingsContributionReminder,
            "savings_partial" => p.SavingsGoalReminder && s.PartialContributionAlert,
            "savings_missed" => p.SavingsGoalReminder && s.MissedContributionAlert,
            "savings_milestone" => p.SavingsGoalReminder && s.SavingsMilestones,
            "savings_completed" => p.SavingsGoalReminder && s.SavingsCompletion,
            "daily_approaching" or "monthly_approaching" => p.ApproachingLimitAlert,
            "daily_reached" or "daily_exceeded" or "monthly_reached" or "monthly_exceeded" => p.OverspendingAlert,
            "remaining_balance" => p.RemainingBalanceReminder,
            "streak_milestone" => p.SpendingStreakReminder,
            _ => false
        };
    }
}
