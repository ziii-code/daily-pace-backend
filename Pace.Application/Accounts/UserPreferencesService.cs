using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Pace.Domain.Entities;

namespace Pace.Application.Accounts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UpdateThemeRequest
{
    [Required, AllowedValues(UserPreferences.DefaultTheme, UserPreferences.LightTheme, UserPreferences.DarkTheme,
        ErrorMessage = "Choose system, light, or dark.")]
    public string Theme { get; init; } = "";
}

public sealed record PreferencesResponse(string Theme);
public sealed record FullPreferencesResponse(string Theme, NotificationSettings Notifications, string Currency, string Timezone,
    NotificationSchedule Schedule);

public interface IUserPreferencesStore
{
    Task<UserPreferences> FindForUpdateAsync(Guid userId, CancellationToken cancellationToken);
}

public sealed class UserPreferencesService(ICurrentUser current, ISessionStore sessions,
    IUserPreferencesStore preferences, TimeProvider clock)
{
    public Task<FullPreferencesResponse?> GetAsync(CancellationToken cancellationToken) =>
        WithPreferencesAsync((settings, _) => ToResponse(settings), cancellationToken);

    public Task<PreferencesResponse?> SetThemeAsync(UpdateThemeRequest request, CancellationToken cancellationToken) =>
        WithPreferencesAsync((settings, now) =>
        {
            settings.SetTheme(request.Theme, now);
            return new PreferencesResponse(settings.Theme);
        }, cancellationToken);

    public Task<FullPreferencesResponse?> SetNotificationsAsync(UpdateNotificationPreferencesRequest request,
        CancellationToken cancellationToken) =>
        WithPreferencesAsync((settings, now) =>
        {
            settings.SetNotifications(request.ToSettings(), now);
            return ToResponse(settings);
        }, cancellationToken);

    public Task<FullPreferencesResponse?> SetScheduleAsync(NotificationSchedule schedule, CancellationToken token) =>
        WithPreferencesAsync((settings, now) =>
        {
            settings.SetSchedule(schedule, now);
            return ToResponse(settings);
        }, token);

    public Task<FullPreferencesResponse?> SetCurrencyAsync(UpdateCurrencyRequest request, CancellationToken cancellationToken) =>
        WithPreferencesAsync((settings, now) =>
        {
            settings.SetCurrency(request.Currency, now);
            return ToResponse(settings);
        }, cancellationToken);

    public Task<FullPreferencesResponse?> SetTimezoneAsync(UpdateTimezoneRequest request, CancellationToken cancellationToken) =>
        WithPreferencesAsync((settings, now) =>
        {
            settings.SetTimezone(request.Timezone, now);
            return ToResponse(settings);
        }, cancellationToken);

    private static FullPreferencesResponse ToResponse(UserPreferences settings) =>
        new(settings.Theme, settings.GetNotifications(), settings.Currency, settings.Timezone, settings.Schedule ?? new());

    private Task<T?> WithPreferencesAsync<T>(Func<UserPreferences, DateTime, T> action,
        CancellationToken cancellationToken) where T : class
    {
        if (current.UserId is not { } userId || current.SessionId is not { } sessionId)
        {
            return Task.FromResult<T?>(null);
        }

        return sessions.WithAccountLockAsync<T>(userId, async _ =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            if (await sessions.FindEligibleProfileAsync(userId, sessionId, now, cancellationToken) is null)
            {
                return null;
            }

            var settings = await preferences.FindForUpdateAsync(userId, cancellationToken);
            return action(settings, now);
        }, cancellationToken);
    }
}
