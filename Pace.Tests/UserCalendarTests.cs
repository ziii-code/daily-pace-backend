using Pace.Application.Calendar;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Tests;

public sealed class UserCalendarTests
{
    [Fact]
    public void Regional_defaults_and_no_ops_preserve_the_timestamp()
    {
        var now = Utc(2026, 1, 1);
        var preferences = new UserPreferences(Guid.NewGuid(), now.UtcDateTime);
        Assert.Equal("NGN", preferences.Currency);
        Assert.Equal("Africa/Lagos", preferences.Timezone);
        preferences.SetCurrency("NGN", now.AddDays(1).UtcDateTime);
        preferences.SetTimezone("Africa/Lagos", now.AddDays(1).UtcDateTime);
        Assert.Equal(now.UtcDateTime, preferences.UpdatedAt);
        foreach (var currency in RegionalPreferences.SupportedCurrencies)
        {
            preferences.SetCurrency(currency, now.AddDays(1).UtcDateTime);
            Assert.Equal(currency, preferences.Currency);
        }
        Assert.Throws<ArgumentException>(() => preferences.SetCurrency("usd", now.UtcDateTime));
        Assert.Throws<ArgumentException>(() => preferences.SetTimezone("+01:00", now.UtcDateTime));
    }

    [Theory]
    [InlineData("Africa/Lagos", true)]
    [InlineData("America/New_York", true)]
    [InlineData("Asia/Kathmandu", true)]
    [InlineData("UTC", true)]
    [InlineData("america/new_york", false)]
    [InlineData("Eastern Standard Time", false)]
    [InlineData("+05:45", false)]
    [InlineData("UTC+01:00", false)]
    [InlineData("Africa/Invalid", false)]
    public void Uses_case_sensitive_iana_ids(string id, bool valid) =>
        Assert.Equal(valid, RegionalPreferences.FindTimezone(id) is not null);

    [Fact]
    public void Uses_the_injected_clock_and_resolves_lagos_day_and_month()
    {
        var calendar = new UserCalendar(new FixedClock(Utc(2026, 3, 31, 23)));
        Assert.Equal(new DateOnly(2026, 4, 1), calendar.CurrentLocalDate("Africa/Lagos"));
        Assert.Equal(new DateOnly(2026, 3, 31), calendar.LocalDateAt(Utc(2026, 3, 31, 23), "America/New_York"));
        Assert.Equal(new UtcCalendarRange(Utc(2026, 3, 31, 23), Utc(2026, 4, 1, 23)),
            calendar.LocalDay(new DateOnly(2026, 4, 1), "Africa/Lagos"));
        Assert.Equal(new UtcCalendarRange(Utc(2026, 3, 31, 23), Utc(2026, 4, 30, 23)),
            calendar.LocalMonth(new DateOnly(2026, 4, 16), "Africa/Lagos"));
    }

    [Fact]
    public void Day_and_month_boundaries_follow_daylight_saving_changes()
    {
        var calendar = new UserCalendar(TimeProvider.System);
        const string zone = "America/New_York";
        Assert.Equal(new UtcCalendarRange(Utc(2026, 3, 8, 5), Utc(2026, 3, 9, 4)),
            calendar.LocalDay(new DateOnly(2026, 3, 8), zone));
        Assert.Equal(new UtcCalendarRange(Utc(2026, 11, 1, 4), Utc(2026, 11, 2, 5)),
            calendar.LocalDay(new DateOnly(2026, 11, 1), zone));
        Assert.Equal(new UtcCalendarRange(Utc(2026, 3, 1, 5), Utc(2026, 4, 1, 4)),
            calendar.LocalMonth(new DateOnly(2026, 3, 12), zone));
        Assert.Equal(new UtcCalendarRange(Utc(2026, 11, 1, 4), Utc(2026, 12, 1, 5)),
            calendar.LocalMonth(new DateOnly(2026, 11, 12), zone));
    }

    [Fact]
    public void Entirely_skipped_date_is_an_empty_interval()
    {
        var calendar = new UserCalendar(TimeProvider.System);
        var transition = Utc(2011, 12, 30, 10);
        Assert.Equal(new UtcCalendarRange(transition, transition),
            calendar.LocalDay(new DateOnly(2011, 12, 30), "Pacific/Apia"));
    }

    private static DateTimeOffset Utc(int year, int month, int day, int hour = 0) =>
        new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
