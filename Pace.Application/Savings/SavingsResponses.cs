using System.Globalization;
using Pace.Application.Calendar;
using Pace.Application.Finances;
using Pace.Domain.Entities;

namespace Pace.Application.Savings;

public static class SavingsResponses
{
    public static SavingsContributionResponse Contribution(SavingsContribution row) =>
        new(row.Id, row.PlanId, row.ClientSubmissionId, FinancialAmounts.Format(row.Amount), row.ContributionDate,
            row.Notes, DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc));

    public static SavingsPlanResponse Plan(SavingsPlan plan, SavingsTotals totals, SavingsReminder reminder, DateOnly today)
    {
        var saved = plan.InitialSavedAmount + totals.Amount;
        var status = SavingsSchedule.Status(plan, today);
        var remaining = plan.TargetAmount is { } target ? Math.Max(0, target - saved) : (decimal?)null;
        var progress = plan.TargetAmount is { } amount
            ? decimal.Round(saved / amount * 100, 2, MidpointRounding.AwayFromZero) : (decimal?)null;
        var count = SavingsSchedule.RemainingPeriods(plan, today);
        var suggestion = count is > 0 && remaining > 0 ? decimal.Ceiling(remaining.Value * 100 / count.Value) / 100 : (decimal?)null;
        var days = plan.TargetDate is { } date ? Math.Max(0, date.DayNumber - today.DayNumber) : (int?)null;
        return new(plan.Id, plan.ClientSubmissionId, plan.Type, plan.Name, plan.Currency, plan.StartDate, plan.Frequency,
            Money(plan.TargetAmount), plan.TargetDate, Money(plan.ExpectedContributionAmount),
            FinancialAmounts.Format(plan.InitialSavedAmount), FinancialAmounts.Format(saved), totals.Count, status,
            Money(remaining), progress, plan.CompletedOn, days, today > plan.TargetDate, status == "completed_late",
            Money(suggestion), count, reminder, DateTime.SpecifyKind(plan.CreatedAt, DateTimeKind.Utc));
    }

    public static SavingsReminder Reminder(SavingsPlan plan, DateOnly today, DateTimeOffset now, string zone, bool allowed,
        UserCalendar calendar, SavingsPeriodResponse? current, SavingsPeriodResponse? lastClosed)
    {
        var duePeriod = current;
        if (plan.CompletedOn.HasValue || duePeriod is { Outcome: "completed" or "exceeded" })
            duePeriod = null;
        var due = duePeriod?.End;
        if (due is null && !plan.CompletedOn.HasValue && plan.Frequency != SavingsPlan.Flexible)
        {
            var next = current is not null ? current.End.AddDays(1) : plan.StartDate;
            if (next > today)
                due = SavingsSchedule.PeriodAt(plan, next)?.End;
        }

        var instant = due is { } date ? calendar.LocalTimeAt(date, plan.ReminderTime, zone) : (DateTimeOffset?)null;
        var state = plan.CompletedOn.HasValue ? "completed" : plan.Frequency == SavingsPlan.Flexible ? "unscheduled" :
            today > SavingsSchedule.EndOfSchedule(plan) ? "schedule_ended" :
            current?.Outcome ?? "upcoming";
        return new(true, allowed, plan.ReminderTime.ToString("HH:mm", CultureInfo.InvariantCulture), zone,
            state, due, instant, allowed && due == today && instant <= now, current, lastClosed);
    }

    private static string? Money(decimal? value) => value.HasValue ? FinancialAmounts.Format(value.Value) : null;
}
