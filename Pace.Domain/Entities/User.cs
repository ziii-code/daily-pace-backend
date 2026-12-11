using System.Net.Mail;

namespace Pace.Domain.Entities;

public sealed class User
{
    public const int NameMaxLength = 100;
    public const int NicknameMaxLength = 30;
    public const int EmailMaxLength = 254;
    public const int PasswordHashMaxLength = 512;

    private User()
    {
    }

    public User(string firstName, string lastName, string? nickname, string email, string passwordHash)
    {
        FirstName = RequireText(firstName, NameMaxLength, nameof(firstName));
        LastName = RequireText(lastName, NameMaxLength, nameof(lastName));
        Nickname = string.IsNullOrWhiteSpace(nickname)
            ? null
            : RequireText(nickname, NicknameMaxLength, nameof(nickname));

        Email = RequireText(email, EmailMaxLength, nameof(email));
        if (!IsValidEmail(Email))
        {
            throw new ArgumentException("Enter a valid email address.", nameof(email));
        }

        NormalizedEmail = NormalizeEmail(Email);
        PasswordHash = RequireText(passwordHash, PasswordHashMaxLength, nameof(passwordHash));
        Id = Guid.NewGuid();
        IsActive = true;
        CreatedAt = DateTime.UtcNow;
        UpdatedAt = CreatedAt;
    }

    public Guid Id { get; private set; }
    public string FirstName { get; private set; } = null!;
    public string LastName { get; private set; } = null!;
    public string? Nickname { get; private set; }
    public string Email { get; private set; } = null!;
    public string NormalizedEmail { get; private set; } = null!;
    public string PasswordHash { get; private set; } = null!;
    public bool IsEmailVerified { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public string DisplayName => Nickname ?? FirstName;
    public Guid? ProfilePictureId { get; private set; }

    public void SetProfilePicture(Guid? fileId, DateTime now)
    {
        if (ProfilePictureId != fileId)
        {
            ProfilePictureId = fileId;
            UpdatedAt = now;
        }
    }

    public void VerifyEmail(DateTime now)
    {
        IsEmailVerified = true;
        UpdatedAt = now;
    }

    public static bool IsValidEmail(string email) =>
        MailAddress.TryCreate(email, out var address) &&
        address.Address == email && !email.Any(char.IsWhiteSpace);

    public static string NormalizeEmail(string email) => email.Trim().ToUpperInvariant();

    public void ChangePasswordHash(string passwordHash, DateTime now)
    {
        PasswordHash = RequireText(passwordHash, PasswordHashMaxLength, nameof(passwordHash));
        UpdatedAt = now;
    }

    public void UpdateProfile(string firstName, string lastName, string? nickname, DateTime now)
    {
        var first = RequireText(firstName, NameMaxLength, nameof(firstName));
        var last = RequireText(lastName, NameMaxLength, nameof(lastName));
        var preferred = string.IsNullOrWhiteSpace(nickname) ? null : RequireText(nickname, NicknameMaxLength, nameof(nickname));
        if (FirstName == first && LastName == last && Nickname == preferred)
        {
            return;
        }

        FirstName = first;
        LastName = last;
        Nickname = preferred;
        UpdatedAt = now;
    }

    private static string RequireText(string? value, int maxLength, string parameterName)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > maxLength)
        {
            throw new ArgumentException($"Enter between 1 and {maxLength} characters.", parameterName);
        }

        return trimmed;
    }
}
