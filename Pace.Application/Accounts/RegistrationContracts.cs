using System.ComponentModel.DataAnnotations;
using Pace.Domain.Entities;

namespace Pace.Application.Accounts;

public sealed class RegistrationRequest
{
    [Required(AllowEmptyStrings = true)]
    public string? FirstName { get; init; }

    [Required(AllowEmptyStrings = true)]
    public string? LastName { get; init; }

    public string? Nickname { get; init; }

    [Required(AllowEmptyStrings = true)]
    public string? Email { get; init; }

    [Required(AllowEmptyStrings = true)]
    public string? Password { get; init; }

    [Required(AllowEmptyStrings = true)]
    public string? ConfirmPassword { get; init; }
}

public sealed record RegistrationResponse(Guid Id, string Email, string DisplayName, bool IsEmailVerified);

public sealed record RegistrationResult(
    RegistrationResponse? Account = null,
    Dictionary<string, string[]>? Errors = null,
    bool EmailConflict = false);

public interface IUserRegistrationStore
{
    Task<bool> TryAddAsync(User user, CancellationToken cancellationToken);
}

public interface IRegistrationPasswordHasher
{
    string Hash(string email, string password);
}
