using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Pace.Domain.Entities;

namespace Pace.Application.Accounts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UpdateProfileRequest : IValidatableObject
{
    [Required(AllowEmptyStrings = true)]
    public string FirstName { get; init; } = "";

    [Required(AllowEmptyStrings = true)]
    public string LastName { get; init; } = "";

    public string? Nickname { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (FirstName.Trim().Length is 0 or > User.NameMaxLength)
        {
            yield return new($"First name must have 1 to {User.NameMaxLength} characters after trimming.", [nameof(FirstName)]);
        }
        if (LastName.Trim().Length is 0 or > User.NameMaxLength)
        {
            yield return new($"Last name must have 1 to {User.NameMaxLength} characters after trimming.", [nameof(LastName)]);
        }
        if (Nickname?.Trim().Length > User.NicknameMaxLength)
        {
            yield return new($"Nickname must have at most {User.NicknameMaxLength} characters after trimming.", [nameof(Nickname)]);
        }
    }
}

public sealed class UserProfileService(ICurrentUser current, ISessionStore sessions, TimeProvider clock)
{
    public Task<AccountProfile?> UpdateAsync(UpdateProfileRequest request, CancellationToken cancellationToken)
    {
        if (current.UserId is not { } userId || current.SessionId is not { } sessionId)
        {
            return Task.FromResult<AccountProfile?>(null);
        }

        return sessions.WithAccountLockAsync<AccountProfile>(userId, async user =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var profile = await sessions.FindEligibleProfileAsync(userId, sessionId, now, cancellationToken);
            if (profile is null)
            {
                return null;
            }

            user.UpdateProfile(request.FirstName, request.LastName, request.Nickname, now);
            return profile with
            {
                FirstName = user.FirstName, LastName = user.LastName,
                Nickname = user.Nickname, DisplayName = user.DisplayName
            };
        }, cancellationToken);
    }
}
