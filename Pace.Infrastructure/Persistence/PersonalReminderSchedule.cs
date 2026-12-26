using Microsoft.EntityFrameworkCore;
using Pace.Application.Calendar;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

internal sealed class PersonalReminderSchedule(PaceDbContext db, UserCalendar calendar)
{
    public async Task<int> GenerateAsync(UserPreferences prefs, DateTimeOffset now, CancellationToken token)
    {
        var settings = prefs.GetNotifications();
        var upcoming = settings.Allows(PersonalReminderAlert.Upcoming);
        var overdue = settings.Allows(PersonalReminderAlert.Overdue);
        if (!upcoming && !overdue)
            return 0;

        var owner = prefs.UserId;
        var reminders = await db.PersonalReminders.Where(r => r.UserId == owner && r.CompletedAt == null)
            .ToListAsync(token);
        var events = new List<FinancialNotification>();
        void Wake(DateTimeOffset at)
        {
            if (at > now && at.UtcDateTime < prefs.NextFinancialCheckUtc)
                prefs.ScheduleFinancialCheck(at);
        }

        foreach (var row in reminders)
        {
            DateTimeOffset Due(DateOnly date) => calendar.LocalTimeAt(date, row.LocalTime, row.Timezone);
            var lead = TimeSpan.FromMinutes(row.LeadMinutes);
            var due = Due(row.Occurrence);
            if (now >= due && row.Recurrence != "once")
            {
                // Skip stale periods after downtime. Keep the current occurrence overdue
                // until the next occurrence enters its upcoming window.
                var local = calendar.LocalDateAt(now + lead, row.Timezone);
                var next = row.NextAfter(row.Occurrence);
                if (next.HasValue && Due(next.Value) <= now + lead)
                {
                    var last = Due(local) <= now + lead ? local : local.AddDays(-1);
                    row.Advance(row.LatestOnOrBefore(last));
                    due = Due(row.Occurrence);
                }
            }

            if (upcoming)
                Wake(due - lead);
            Wake(due);
            if (row.NextAfter(row.Occurrence) is { } following)
                Wake(Due(following) - lead);

            var late = now >= due;
            if (late ? !overdue : !upcoming || now < due - lead)
                continue;
            var kind = late ? "personal_overdue" : "personal_upcoming";
            var key = $"p{(late ? 'o' : 'u')}:{row.OccurrenceId:N}";
            events.Add(new(Guid.NewGuid(), owner, kind, key, row.Occurrence, null, null, now.UtcDateTime)
                { ReminderId = row.Id });
        }

        if (events.Count == 0)
            return 0;
        var keys = events.Select(n => n.EventKey).ToArray();
        var existing = await db.FinancialNotifications.Where(n => n.UserId == owner && keys.Contains(n.EventKey))
            .Select(n => n.EventKey).ToHashSetAsync(token);
        db.FinancialNotifications.AddRange(events.Where(n => !existing.Contains(n.EventKey)));
        return events.Count - existing.Count;
    }
}
