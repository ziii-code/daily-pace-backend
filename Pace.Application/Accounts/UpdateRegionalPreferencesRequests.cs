using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Pace.Domain.Preferences;

namespace Pace.Application.Accounts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UpdateCurrencyRequest
{
    [Required, StringLength(3, MinimumLength = 3)]
    [SupportedCurrency]
    public string Currency { get; init; } = "";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UpdateTimezoneRequest
{
    [Required, StringLength(RegionalPreferences.TimezoneMaxLength)]
    [IanaTimezone]
    public string Timezone { get; init; } = "";
}

internal sealed class SupportedCurrencyAttribute() : ValidationAttribute("Choose a supported uppercase currency code.")
{
    public override bool IsValid(object? value) =>
        value is string currency && RegionalPreferences.IsSupportedCurrency(currency);
}

internal sealed class IanaTimezoneAttribute() : ValidationAttribute("Choose a valid IANA time zone identifier.")
{
    public override bool IsValid(object? value) =>
        value is string timezone && RegionalPreferences.FindTimezone(timezone) is not null;
}
