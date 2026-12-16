using NodaTime;
using Pace.Domain.Preferences;

namespace Pace.Application.Calendar;

/// <summary>A half-open interval for querying UTC timestamps.</summary>
public readonly record struct UtcCalendarRange(DateTimeOffset StartInclusive, DateTimeOffset EndExclusive);

public sealed class UserCalendar(TimeProvider clock)
{
    public DateOnly CurrentLocalDate(string timezone) => LocalDateAt(clock.GetUtcNow(), timezone);

    public DateOnly LocalDateAt(DateTimeOffset instant, string timezone)
    {
        var date = Instant.FromDateTimeOffset(instant).InZone(Resolve(timezone)).Date;
        return new DateOnly(date.Year, date.Month, date.Day);
    }

    public UtcCalendarRange LocalDay(DateOnly date, string timezone) =>
        Range(date, date.AddDays(1), Resolve(timezone));

    public DateTimeOffset LocalTimeAt(DateOnly date, TimeOnly time, string timezone)
    {
        var local = new LocalDate(date.Year, date.Month, date.Day).At(new LocalTime(time.Hour, time.Minute));
        var mapping = Resolve(timezone).MapLocal(local);
        return (mapping.Count == 0 ? mapping.LateInterval.Start : mapping.First().ToInstant()).ToDateTimeOffset();
    }

    public UtcCalendarRange LocalMonth(DateOnly date, string timezone)
    {
        var first = new DateOnly(date.Year, date.Month, 1);
        return Range(first, first.AddMonths(1), Resolve(timezone));
    }

    private static UtcCalendarRange Range(DateOnly start, DateOnly end, DateTimeZone zone) =>
        new(Boundary(start, zone).ToDateTimeOffset(), Boundary(end, zone).ToDateTimeOffset());

    private static Instant Boundary(DateOnly date, DateTimeZone zone)
    {
        var midnight = zone.MapLocal(new LocalDate(date.Year, date.Month, date.Day).AtMidnight());
        // Gaps start at the first valid instant. Repeated midnight starts at its earlier occurrence.
        return midnight.Count == 0 ? midnight.LateInterval.Start : midnight.First().ToInstant();
    }

    private static DateTimeZone Resolve(string timezone) => RegionalPreferences.FindTimezone(timezone)
        ?? throw new ArgumentException("Choose a valid IANA time zone identifier.", nameof(timezone));
}
