using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pace.Application.Calendar;
using Pace.Application.Finances;
using Pace.Application.Savings;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

// Evaluated under the same account lock as financial writes and manual synchronization.
internal sealed class ScheduledNotifications(PaceDbContext db, UserCalendar calendar)
{
    public async Task<int> GenerateAsync(UserPreferences prefs, DateTimeOffset now, CancellationToken token)
    {
        var owner = prefs.UserId;
        var zone = prefs.Timezone;
        var today = calendar.LocalDateAt(now, zone);
        var next = calendar.LocalDay(today, zone).EndExclusive;
        var schedule = prefs.Schedule ?? new();
        var candidates = new List<FinancialNotification>();

        bool Due(TimeOnly time)
        {
            var instant = calendar.LocalTimeAt(today, time, zone);
            if (instant <= now)
                return true;
            if (instant < next)
                next = instant;
            return false;
        }

        bool DueAt(string time) => Due(TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture));

        void Daily(string kind, bool summary = false) =>
            candidates.Add(new(Guid.NewGuid(), owner, kind, FormattableString.Invariant($"{kind}:{today:yyyyMMdd}"),
                today, summary ? prefs.Currency : null, null, now.UtcDateTime));

        // Prompts are independent of the number of transactions recorded today.
        if (schedule.IncomeReminder && DueAt(schedule.IncomeTime))
            Daily("income_reminder");
        if (prefs.DailySpendingReminder && schedule.ExpenseReminder && DueAt(schedule.ExpenseTime))
            Daily("expense_reminder");
        if (schedule.FinancialCheckIn && DueAt(schedule.CheckInTime))
            Daily("financial_check_in");
        if (prefs.EndOfDaySummary && DueAt(schedule.EndOfDayTime))
            Daily("end_of_day_summary", true);
        if (prefs.WeeklySpendingReport && today.DayOfWeek == DayOfWeek.Sunday && DueAt(schedule.WeeklyTime))
            Daily("weekly_summary", true);

        if (prefs.SavingsGoalReminder)
        {
            var yesterday = today.AddDays(-1);
            var plans = await db.SavingsPlans.AsNoTracking().Where(p => p.UserId == owner &&
                p.Frequency != SavingsPlan.Flexible && p.StartDate <= today && p.CompletedOn == null &&
                (p.TargetDate == null || p.TargetDate >= yesterday)).ToListAsync(token);
            var periods = new List<(SavingsPlan Plan, SavingsPeriod Period, bool Closed)>();
            foreach (var plan in plans)
            {
                if (schedule.SavingsContributionReminder && SavingsSchedule.PeriodAt(plan, today) is { } current &&
                    current.End == today && Due(plan.ReminderTime))
                    periods.Add((plan, current, false));
                if ((schedule.MissedContributionAlert || schedule.PartialContributionAlert) &&
                    SavingsSchedule.LastClosed(plan, today) is { } closed && closed.End == yesterday &&
                    DueAt(schedule.ContributionAlertTime))
                    periods.Add((plan, closed, true));
            }

            if (periods.Count > 0)
            {
                var start = periods.Min(p => p.Period.Start);
                var ids = periods.Select(p => p.Plan.Id).Distinct().ToArray();
                var totals = await db.SavingsContributions.Where(c => c.UserId == owner && ids.Contains(c.PlanId) &&
                        c.ContributionDate >= start && c.ContributionDate <= today)
                    .GroupBy(c => new { c.PlanId, c.ContributionDate })
                    .Select(g => new { g.Key.PlanId, g.Key.ContributionDate, Amount = g.Sum(c => c.Amount) })
                    .ToListAsync(token);
                var byPlan = totals.ToLookup(t => t.PlanId);
                foreach (var (plan, period, closed) in periods)
                {
                    var saved = byPlan[plan.Id].Where(t => t.ContributionDate >= period.Start &&
                        t.ContributionDate <= period.End).Sum(t => t.Amount);
                    var outcome = SavingsSchedule.Describe(plan, period, saved, today).Outcome;
                    var kind = (closed, outcome) switch
                    {
                        (false, "pending" or "partial") => "savings_reminder",
                        (true, "missed") when schedule.MissedContributionAlert => "savings_missed",
                        (true, "partial") when schedule.PartialContributionAlert => "savings_partial",
                        _ => null
                    };
                    if (kind is null)
                        continue;
                    // One reminder and one closing outcome per plan period, even after backdated edits.
                    var key = FormattableString.Invariant($"s{(closed ? 'c' : 'r')}:{plan.Id:N}:{period.End:yyyyMMdd}");
                    candidates.Add(new(Guid.NewGuid(), owner, kind, key, period.End, plan.Currency, null,
                        now.UtcDateTime) { SavingsPlanId = plan.Id });
                }
            }
        }

        prefs.ScheduleFinancialCheck(next);
        if (candidates.Count == 0)
            return 0;
        var keys = candidates.Select(c => c.EventKey).ToArray();
        var existing = await db.FinancialNotifications.Where(n => n.UserId == owner && keys.Contains(n.EventKey))
            .Select(n => n.EventKey).ToHashSetAsync(token);
        foreach (var item in candidates.Where(c => !existing.Contains(c.EventKey)))
        {
            if (item.Kind is "end_of_day_summary" or "weekly_summary")
            {
                var start = item.Kind == "weekly_summary" ? today.AddDays(-6) : today;
                item.SetSummary(await SummaryAsync(owner, prefs.Currency, start, today, token));
            }
            db.FinancialNotifications.Add(item);
        }
        return candidates.Count - existing.Count;
    }

    private async Task<NotificationSummary> SummaryAsync(Guid owner, string currency, DateOnly start, DateOnly through,
        CancellationToken token)
    {
        var income = await db.Incomes.Where(i => i.UserId == owner && i.Currency == currency && i.DeletedAt == null &&
            i.IncomeDate >= start && i.IncomeDate <= through).SumAsync(i => i.Amount, token);
        var expenses = await db.Expenses.Where(e => e.UserId == owner && e.Currency == currency && e.DeletedAt == null &&
            e.ExpenseDate >= start && e.ExpenseDate <= through).SumAsync(e => e.Amount, token);
        var savings = await (from c in db.SavingsContributions
            join p in db.SavingsPlans on c.PlanId equals p.Id
            where c.UserId == owner && p.UserId == owner && p.Currency == currency &&
                c.ContributionDate >= start && c.ContributionDate <= through
            select c.Amount).SumAsync(token);
        return new(start, through, FinancialAmounts.Format(income), FinancialAmounts.Format(expenses),
            FinancialAmounts.Format(income - expenses), FinancialAmounts.Format(savings));
    }
}
