using Pace.Domain.Entities;
using Pace.Application.Finances;

namespace Pace.Application.Savings;

public static class SavingsSchedule
{
    public static string Status(SavingsPlan plan, DateOnly today) => plan.CompletedOn is { } completed
        ? plan.TargetDate is { } target && completed > target ? "completed_late" : "completed"
        : today < plan.StartDate ? "upcoming"
        : plan.TargetAmount.HasValue && plan.TargetDate is { } deadline && today > deadline ? "overdue" : "active";

    public static DateOnly? EndOfSchedule(SavingsPlan plan) => (plan.TargetDate, plan.CompletedOn) switch
    {
        ({ } deadline, { } completed) => deadline < completed ? deadline : completed,
        ({ } deadline, null) => deadline,
        (null, { } completed) => completed,
        _ => null
    };

    public static SavingsPeriod? PeriodAt(SavingsPlan plan, DateOnly date)
    {
        if (plan.Frequency == SavingsPlan.Flexible || date < plan.StartDate || date > EndOfSchedule(plan))
            return null;
        var index = Index(plan, date);
        var start = Start(plan, index);
        var end = Start(plan, index + 1).AddDays(-1);
        if (EndOfSchedule(plan) is { } last && last < end)
            end = last;
        return new(start, end);
    }

    public static SavingsPeriod? LastClosed(SavingsPlan plan, DateOnly today)
    {
        if (today <= plan.StartDate || plan.Frequency == SavingsPlan.Flexible)
            return null;
        var previous = today.AddDays(-1);
        if (EndOfSchedule(plan) is { } end && end < previous)
            previous = end;
        var period = PeriodAt(plan, previous);
        return period is { } candidate && candidate.End < today
            ? candidate
            : period is { } current && current.Start > plan.StartDate ? PeriodAt(plan, current.Start.AddDays(-1)) : null;
    }

    public static int? RemainingPeriods(SavingsPlan plan, DateOnly today)
    {
        if (plan.TargetAmount is null || plan.TargetDate is not { } target || plan.CompletedOn.HasValue ||
            plan.Frequency == SavingsPlan.Flexible || today > target)
            return null;
        return Index(plan, target) - Index(plan, today < plan.StartDate ? plan.StartDate : today) + 1;
    }

    public static SavingsPeriodResponse Describe(SavingsPlan plan, SavingsPeriod period, decimal saved, DateOnly today)
    {
        var outcome = period.Start > today && saved == 0 ? "upcoming"
            : saved == 0 ? period.End < today ? "missed" : "pending"
            : plan.ExpectedContributionAmount is not { } expected ? "completed"
            : saved < expected ? "partial" : saved == expected ? "completed" : "exceeded";
        return new(period.Start, period.End, FinancialAmounts.Format(saved), outcome);
    }

    private static int Index(SavingsPlan plan, DateOnly date)
    {
        var days = date.DayNumber - plan.StartDate.DayNumber;
        if (plan.Frequency != SavingsPlan.Monthly)
            return plan.Frequency == SavingsPlan.Weekly ? days / 7 : days;
        var months = (date.Year - plan.StartDate.Year) * 12 + date.Month - plan.StartDate.Month;
        return date < plan.StartDate.AddMonths(months) ? months - 1 : months;
    }

    private static DateOnly Start(SavingsPlan plan, int index) => plan.Frequency switch
    {
        SavingsPlan.Monthly => plan.StartDate.AddMonths(index),
        SavingsPlan.Weekly => plan.StartDate.AddDays(index * 7),
        _ => plan.StartDate.AddDays(index)
    };
}
