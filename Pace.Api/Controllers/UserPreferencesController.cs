using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Application.Accounts;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/users/me/preferences")]
public sealed class UserPreferencesController(UserPreferencesService preferences) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Get the authenticated user's preferences")]
    [EndpointDescription("Returns the theme and saved notification settings. Spending and personal reminders have independent master switches.")]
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
}
