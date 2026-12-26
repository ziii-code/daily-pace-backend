namespace Pace.Domain.Entities;

public sealed class PersonalReminder
{
    private PersonalReminder() { }
    public PersonalReminder(Guid owner) => UserId = owner;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid UserId { get; private set; }
    public string Title { get; private set; } = "";
    public string Timezone { get; private set; } = "";
    public string Recurrence { get; private set; } = "";
    public DateOnly StartDate { get; private set; }
    public DateOnly Occurrence { get; private set; }
    public TimeOnly LocalTime { get; private set; }
    public int LeadMinutes { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public Guid OccurrenceId { get; private set; } = Guid.NewGuid();

    public void Configure(string title, DateOnly date, TimeOnly time, string timezone, string recurrence, int lead)
    {
        Title = title.Trim();
        LeadMinutes = lead;
        if (StartDate == date && LocalTime == time && Timezone == timezone && Recurrence == recurrence)
            return;

        // A wall-clock edit must not rewind completed periods to the original start date.
        if (StartDate != date || Recurrence != recurrence)
            StartDate = Occurrence = date;
        LocalTime = time;
        Timezone = timezone;
        Recurrence = recurrence;
        CompletedAt = null;
        OccurrenceId = Guid.NewGuid();
    }

    // Anchor monthly occurrences to the original date (Jan 31 -> Feb 28 -> Mar 31).
    public DateOnly? NextAfter(DateOnly date)
    {
        if (Recurrence == "once" || date.Year >= 9999)
            return null;
        if (date < StartDate)
            return StartDate;
        if (Recurrence == "monthly")
        {
            var months = (date.Year - StartDate.Year) * 12 + date.Month - StartDate.Month;
            var candidate = StartDate.AddMonths(months);
            return candidate > date ? candidate : StartDate.AddMonths(months + 1);
        }
        var interval = Recurrence == "weekly" ? 7 : 1;
        return StartDate.AddDays(((date.DayNumber - StartDate.DayNumber) / interval + 1) * interval);
    }

    public DateOnly LatestOnOrBefore(DateOnly date)
    {
        if (Recurrence == "monthly")
        {
            var months = (date.Year - StartDate.Year) * 12 + date.Month - StartDate.Month;
            return StartDate.AddMonths(StartDate.AddMonths(months) > date ? months - 1 : months);
        }
        return Recurrence == "weekly" ? date.AddDays(-((date.DayNumber - StartDate.DayNumber) % 7)) : date;
    }

    public void Advance(DateOnly next)
    {
        Occurrence = next;
        OccurrenceId = Guid.NewGuid();
    }

    public void Complete(DateTime now, DateOnly dueThrough)
    {
        if (NextAfter(dueThrough > Occurrence ? dueThrough : Occurrence) is { } next)
            Advance(next);
        else
            CompletedAt ??= now;
    }
}
