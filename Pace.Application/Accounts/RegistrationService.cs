using Pace.Domain.Entities;

namespace Pace.Application.Accounts;

public sealed class RegistrationService(IUserRegistrationStore store, IRegistrationPasswordHasher passwordHasher)
{
    public const int PasswordMinLength = 8;
    public const int PasswordMaxLength = 128;

    public async Task<RegistrationResult> RegisterAsync(
        RegistrationRequest request, CancellationToken cancellationToken = default)
    {
        var firstName = request.FirstName?.Trim();
        var lastName = request.LastName?.Trim();
        var nickname = request.Nickname?.Trim();
        var email = request.Email?.Trim();
        var password = request.Password;
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrEmpty(firstName) || firstName.Length > User.NameMaxLength)
        {
            errors[nameof(request.FirstName)] = [$"Enter a first name with 1 to {User.NameMaxLength} characters."];
        }

        if (string.IsNullOrEmpty(lastName) || lastName.Length > User.NameMaxLength)
        {
            errors[nameof(request.LastName)] = [$"Enter a last name with 1 to {User.NameMaxLength} characters."];
        }

        if (nickname?.Length > User.NicknameMaxLength)
        {
            errors[nameof(request.Nickname)] = [$"Nickname can have at most {User.NicknameMaxLength} characters."];
        }

        if (string.IsNullOrEmpty(email) || email.Length > User.EmailMaxLength || !User.IsValidEmail(email))
        {
            errors[nameof(request.Email)] = [$"Enter a valid email address with at most {User.EmailMaxLength} characters."];
        }

        if (string.IsNullOrWhiteSpace(password) || password.Length is < PasswordMinLength or > PasswordMaxLength)
        {
            errors[nameof(request.Password)] = [$"Enter a password with {PasswordMinLength} to {PasswordMaxLength} characters."];
        }

        if (string.IsNullOrEmpty(request.ConfirmPassword) ||
            !string.Equals(request.ConfirmPassword, password, StringComparison.Ordinal))
        {
            errors[nameof(request.ConfirmPassword)] = ["Confirm the password exactly as entered."];
        }

        if (errors.Count > 0)
        {
            return new RegistrationResult(Errors: errors);
        }

        var passwordHash = passwordHasher.Hash(email!, password!);
        var user = new User(firstName!, lastName!, nickname, email!, passwordHash);
        if (!await store.TryAddAsync(user, cancellationToken))
        {
            return new RegistrationResult(EmailConflict: true);
        }

        return new RegistrationResult(Account: new(user.Id, user.Email, user.DisplayName, user.IsEmailVerified));
    }
}
