using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Application.Accounts;
using Pace.Domain.Entities;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/users/me/preferences")]
public sealed class UserPreferencesController(UserPreferencesService preferences) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Get the authenticated user's preferences")]
    [EndpointDescription("Returns the theme, preferred currency, IANA time zone, and saved notification settings.")]
    [ProducesResponseType<FullPreferencesResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<FullPreferencesResponse>> Get(CancellationToken cancellationToken)
    {
        var result = await preferences.GetAsync(cancellationToken);
        return result is null ? Unauthorized() : Ok(result);
    }

    [HttpPut("notifications")]
    [EndpointSummary("Replace the authenticated user's notification preferences")]
    [EndpointDescription("""
        Submit all twelve boolean fields. Turning off either master switch preserves the individual settings it governs.

        Example:
        ```json
        {
          "notificationsEnabled": true,
          "dailySpendingReminder": true,
          "approachingLimitAlert": true,
          "overspendingAlert": true,
          "remainingBalanceReminder": false,
          "endOfDaySummary": true,
          "weeklySpendingReport": true,
          "savingsGoalReminder": true,
          "spendingStreakReminder": true,
          "personalRemindersEnabled": true,
          "upcomingReminderAlerts": true,
          "overdueReminderAlerts": true
        }
        ```
        """)]
    [ProducesResponseType<FullPreferencesResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<FullPreferencesResponse>> UpdateNotifications(
        UpdateNotificationPreferencesRequest request, CancellationToken cancellationToken)
    {
        var result = await preferences.SetNotificationsAsync(request, cancellationToken);
        return result is null ? Unauthorized() : Ok(result);
    }

    [HttpPut("notifications/schedule")]
    [EndpointSummary("Replace local notification times and individual reminder switches")]
    [EndpointDescription("Use HH:mm in the account time zone. Omitted fields revert to defaults. Weekly reports run Sunday. Daily spending controls expense reminders. Savings goal reminders control the savings group. Set each plan's contribution time on the savings plan.")]
    public async Task<ActionResult<FullPreferencesResponse>> UpdateSchedule(
        NotificationSchedule schedule, CancellationToken token)
    {
        var result = await preferences.SetScheduleAsync(schedule, token);
        return result is null ? Unauthorized() : Ok(result);
    }

    [HttpPut("theme")]
    [EndpointSummary("Set the authenticated user's theme")]
    [EndpointDescription("Accepts exactly one theme value: system, light, or dark. Values must be lowercase.")]
    [ProducesResponseType<PreferencesResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<PreferencesResponse>> Update(UpdateThemeRequest request, CancellationToken cancellationToken)
    {
        var result = await preferences.SetThemeAsync(request, cancellationToken);
        return result is null ? Unauthorized() : Ok(result);
    }

    [HttpPut("currency")]
    [EndpointSummary("Set the authenticated user's preferred currency")]
    [EndpointDescription("Submit one supported uppercase ISO 4217 code. This setting is a preference and does not convert money or represent stored funds.")]
    [ProducesResponseType<FullPreferencesResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<FullPreferencesResponse>> UpdateCurrency(
        UpdateCurrencyRequest request, CancellationToken cancellationToken)
    {
        var result = await preferences.SetCurrencyAsync(request, cancellationToken);
        return result is null ? Unauthorized() : Ok(result);
    }

    [HttpPut("timezone")]
    [EndpointSummary("Set the authenticated user's time zone")]
    [EndpointDescription("Submit one case-sensitive IANA identifier such as Africa/Lagos or America/New_York. UTC offset strings and Windows time zone names are invalid.")]
    [ProducesResponseType<FullPreferencesResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<FullPreferencesResponse>> UpdateTimezone(
        UpdateTimezoneRequest request, CancellationToken cancellationToken)
    {
        var result = await preferences.SetTimezoneAsync(request, cancellationToken);
        return result is null ? Unauthorized() : Ok(result);
    }
}
