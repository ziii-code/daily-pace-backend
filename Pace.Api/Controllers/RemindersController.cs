using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pace.Application.Accounts;
using Pace.Application.Calendar;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;
using Pace.Infrastructure.Persistence;

namespace Pace.Api.Controllers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReminderRequest([Required, MaxLength(160)] string Title, DateOnly Date, string Time,
    string Timezone, [AllowedValues("once", "daily", "weekly", "monthly")] string Recurrence = "once",
    [Range(1, 720)] int LeadMinutes = 30);

[Route("api/reminders")]
public sealed class RemindersController(ICurrentUser current, ISessionStore sessions, TimeProvider clock,
    PaceDbContext db, UserCalendar calendar) : NotificationAccountController(current, sessions, clock)
{
    private IQueryable<PersonalReminder> Owned(Guid owner) => db.PersonalReminders.Where(r => r.UserId == owner);

    private object ViewOf(PersonalReminder r) => new
    {
        r.Id, r.Title, Date = r.StartDate, Time = r.LocalTime.ToString("HH:mm", CultureInfo.InvariantCulture),
        r.Timezone, r.Recurrence, r.LeadMinutes, r.Occurrence, r.OccurrenceId,
        DueAt = calendar.LocalTimeAt(r.Occurrence, r.LocalTime, r.Timezone),
        CompletedAt = r.CompletedAt is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : (DateTime?)null
    };

    [HttpGet]
    public Task<IActionResult> List(CancellationToken token, [Range(1, 1000000)] int page = 1,
        [Range(1, 100)] int pageSize = 20) => LockedAsync(async (owner, _) =>
    {
        var rows = await Owned(owner).AsNoTracking().OrderBy(r => r.CompletedAt != null)
            .ThenBy(r => r.Occurrence).ThenBy(r => r.LocalTime).ThenBy(r => r.Id)
            .Skip((page - 1) * pageSize).Take(pageSize + 1).ToListAsync(token);
        return Ok(new { Items = rows.Take(pageSize).Select(ViewOf).ToArray(), page, pageSize, HasMore = rows.Count > pageSize });
    }, token);

    [HttpGet("{id:guid}")]
    public Task<IActionResult> Get(Guid id, CancellationToken token) => LockedAsync(async (owner, _) =>
        await Owned(owner).SingleOrDefaultAsync(r => r.Id == id, token) is { } row
            ? Ok(ViewOf(row)) : NotFound(), token);

    [HttpPost]
    public Task<IActionResult> Create(ReminderRequest request, CancellationToken token) => Save(null, request, token);

    [HttpPut("{id:guid}")]
    public Task<IActionResult> Update(Guid id, ReminderRequest request, CancellationToken token) => Save(id, request, token);

    private Task<IActionResult> Save(Guid? id, ReminderRequest request, CancellationToken token) =>
        LockedAsync(async (owner, _) =>
        {
            if (request.Date.Year is < 1000 or > 9998 || RegionalPreferences.FindTimezone(request.Timezone) is null ||
                !TimeOnly.TryParseExact(request.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                return BadRequest("Use a valid date, HH:mm time and IANA time zone.");

            var row = id is null ? new PersonalReminder(owner) :
                await Owned(owner).SingleOrDefaultAsync(r => r.Id == id, token);
            if (row is null)
                return NotFound();
            row.Configure(request.Title, request.Date, time, request.Timezone, request.Recurrence, request.LeadMinutes);
            if (id is null)
                db.PersonalReminders.Add(row);
            await WakeAsync(owner, token);
            return id is null ? CreatedAtAction(nameof(Get), new { id = row.Id }, ViewOf(row)) : Ok(ViewOf(row));
        }, token);

    [HttpPut("{id:guid}/complete")]
    [EndpointDescription("Recurring reminders require the current occurrenceId query parameter to prevent double completion.")]
    public Task<IActionResult> Complete(Guid id, CancellationToken token, [FromQuery] Guid? occurrenceId = null) =>
        LockedAsync(async (owner, now) =>
        {
            var row = await Owned(owner).SingleOrDefaultAsync(r => r.Id == id, token);
            if (row is null)
                return NotFound();
            if (row.Recurrence != "once" && occurrenceId is null)
                return BadRequest("Supply occurrenceId for a recurring reminder.");
            if (occurrenceId.HasValue && occurrenceId != row.OccurrenceId)
                return Conflict();
            // A previous overdue occurrence may still be visible before today's scheduled instant.
            var today = calendar.LocalDateAt(now, row.Timezone);
            var through = calendar.LocalTimeAt(today, row.LocalTime, row.Timezone) > now ? today.AddDays(-1) : today;
            row.Complete(now.UtcDateTime, through);
            await WakeAsync(owner, token);
            return Ok(ViewOf(row));
        }, token);

    [HttpDelete("{id:guid}")]
    public Task<IActionResult> Delete(Guid id, CancellationToken token) => LockedAsync(async (owner, _) =>
    {
        var row = await Owned(owner).SingleOrDefaultAsync(r => r.Id == id, token);
        if (row is null)
            return NotFound();
        db.PersonalReminders.Remove(row);
        await WakeAsync(owner, token);
        return NoContent();
    }, token);

    private async Task WakeAsync(Guid owner, CancellationToken token) =>
        (await db.UserPreferences.SingleAsync(p => p.UserId == owner, token)).RequestFinancialCheck();
}
