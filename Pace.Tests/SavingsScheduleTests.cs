using Pace.Application.Calendar;
using Pace.Application.Savings;
using Pace.Domain.Entities;

namespace Pace.Tests;

public sealed class SavingsScheduleTests
{
    [Fact]
    public void Monthly_windows_clamp_to_leap_day_without_moving_the_original_anchor()
    {
        var start = new DateOnly(2028, 1, 31);
        var plan = Plan(start, SavingsPlan.Monthly, new DateOnly(2028, 4, 10));
        Assert.Equal(new(new DateOnly(2028, 1, 31), new DateOnly(2028, 2, 28)),
            SavingsSchedule.PeriodAt(plan, new(2028, 2, 28)));
        Assert.Equal(new(new DateOnly(2028, 2, 29), new DateOnly(2028, 3, 30)),
            SavingsSchedule.PeriodAt(plan, new(2028, 3, 1)));
        Assert.Equal(new(new DateOnly(2028, 3, 31), new DateOnly(2028, 4, 10)),
            SavingsSchedule.PeriodAt(plan, new(2028, 4, 10)));
        Assert.Equal(2, SavingsSchedule.RemainingPeriods(plan, new(2028, 3, 1)));
        Assert.Null(SavingsSchedule.PeriodAt(plan, new(2028, 4, 11)));
        var commonYear = Plan(new(2027, 1, 31), SavingsPlan.Monthly);
        Assert.Equal(new DateOnly(2027, 2, 28), SavingsSchedule.PeriodAt(commonYear, new(2027, 3, 1))!.Start);
    }

    [Fact]
    public void Weekly_periods_are_start_anchored_and_remain_pending_until_closed()
    {
        var start = new DateOnly(2026, 12, 3);
        var plan = Plan(start, SavingsPlan.Weekly, start.AddDays(8), 10m);
        var first = SavingsSchedule.PeriodAt(plan, start.AddDays(6))!;
        Assert.Equal(new(start, start.AddDays(6)), first);
        Assert.Equal("pending", SavingsSchedule.Describe(plan, first, 0, first.End).Outcome);
        Assert.Equal("missed", SavingsSchedule.Describe(plan, first, 0, first.End.AddDays(1)).Outcome);
        Assert.Equal("partial", SavingsSchedule.Describe(plan, first, 4, first.End.AddDays(1)).Outcome);
        Assert.Equal("completed", SavingsSchedule.Describe(plan, first, 10, first.End.AddDays(1)).Outcome);
        Assert.Equal("exceeded", SavingsSchedule.Describe(plan, first, 11, first.End.AddDays(1)).Outcome);
        var final = SavingsSchedule.PeriodAt(plan, start.AddDays(8))!;
        Assert.Equal(new(start.AddDays(7), start.AddDays(8)), final);
        Assert.Equal("upcoming", SavingsSchedule.Describe(plan, final, 0, first.End).Outcome);
        Assert.Equal(final, SavingsSchedule.LastClosed(plan, start.AddDays(9)));
    }

    [Fact]
    public void Flexible_expectations_never_create_periods_and_targetless_end_date_is_not_overdue()
    {
        var today = new DateOnly(2026, 12, 12);
        var plan = new SavingsPlan(Guid.NewGuid(), Guid.NewGuid(), [], SavingsPlan.General, "Flexible", "NGN",
            null, today.AddDays(-2), 50, today.AddDays(-8), SavingsPlan.Flexible, 0, new(19, 0), DateTime.UnixEpoch);
        Assert.Null(SavingsSchedule.PeriodAt(plan, today));
        Assert.Null(SavingsSchedule.LastClosed(plan, today));
        Assert.Null(SavingsSchedule.RemainingPeriods(plan, today));
        Assert.Equal("active", SavingsSchedule.Status(plan, today));
    }

    [Fact]
    public void Reminder_resolution_uses_the_first_valid_or_first_repeated_instant()
    {
        var calendar = new UserCalendar(TimeProvider.System);
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 7, 0, 0, TimeSpan.Zero),
            calendar.LocalTimeAt(new(2027, 3, 14), new(2, 30), "America/New_York"));
        Assert.Equal(new DateTimeOffset(2027, 11, 7, 5, 30, 0, TimeSpan.Zero),
            calendar.LocalTimeAt(new(2027, 11, 7), new(1, 30), "America/New_York"));
    }

    private static SavingsPlan Plan(DateOnly start, string frequency, DateOnly? deadline = null, decimal? expected = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), [], SavingsPlan.TargetBased, "Fixture", "NGN", 50, deadline, expected, start,
            frequency, 0, new(19, 0), DateTime.UnixEpoch);
}
