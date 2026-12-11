using System.Collections.Frozen;
using NodaTime;

namespace Pace.Domain.Preferences;

public static class RegionalPreferences
{
    private static readonly FrozenSet<string> IanaIds =
        DateTimeZoneProviders.Tzdb.Ids.ToFrozenSet(StringComparer.Ordinal);

    public const string DefaultCurrency = "NGN";
    public const string DefaultTimezone = "Africa/Lagos";
    public const int TimezoneMaxLength = 100;

    public static IReadOnlyList<string> SupportedCurrencies { get; } =
        Array.AsReadOnly(new[] { DefaultCurrency, "USD", "GBP", "EUR", "GHS", "CAD", "ZAR" });

    public static bool IsSupportedCurrency(string? value) =>
        SupportedCurrencies.Contains(value, StringComparer.Ordinal);

    public static DateTimeZone? FindTimezone(string? id) =>
        id is { Length: > 0 and <= TimezoneMaxLength } && IanaIds.Contains(id) ? DateTimeZoneProviders.Tzdb[id] : null;
}
