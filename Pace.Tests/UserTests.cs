using Pace.Domain.Entities;

namespace Pace.Tests;

public sealed class UserTests
{
    private const string Hash = "test-hash-placeholder";

    [Fact]
    public void New_account_is_active_and_unverified_with_utc_timestamps()
    {
        var user = new User(" Ada ", " Lovelace ", null, "ada@example.com", Hash);

        Assert.NotEqual(Guid.Empty, user.Id);
        Assert.Equal("Ada", user.FirstName);
        Assert.Equal("Lovelace", user.LastName);
        Assert.Equal(Hash, user.PasswordHash);
        Assert.True(user.IsActive);
        Assert.False(user.IsEmailVerified);
        Assert.Equal(DateTimeKind.Utc, user.CreatedAt.Kind);
        Assert.Equal(user.CreatedAt, user.UpdatedAt);
    }

    [Theory]
    [InlineData(null, "Ada")]
    [InlineData("", "Ada")]
    [InlineData("   ", "Ada")]
    [InlineData(" Enchantress ", "Enchantress")]
    public void Display_name_prefers_a_nonblank_nickname(string? nickname, string expected)
    {
        var user = new User("Ada", "Lovelace", nickname, "ada@example.com", Hash);

        Assert.Equal(expected, user.DisplayName);
        Assert.Equal(expected == "Ada" ? null : expected, user.Nickname);
    }

    [Fact]
    public void Email_is_trimmed_and_case_variants_have_the_same_normalized_key()
    {
        var user = new User("Ada", "Lovelace", null, " Ada@Example.com ", Hash);
        var other = new User("Ada", "Lovelace", null, "ada@example.COM", Hash);

        Assert.Equal("Ada@Example.com", user.Email);
        Assert.Equal("ADA@EXAMPLE.COM", user.NormalizedEmail);
        Assert.Equal(user.NormalizedEmail, other.NormalizedEmail);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ada")]
    [InlineData("Ada <ada@example.com>")]
    [InlineData("ada @example.com")]
    [InlineData(".ada@example.com")]
    public void Invalid_email_is_rejected(string email)
    {
        Assert.Throws<ArgumentException>("email", () => new User("Ada", "Lovelace", null, email, Hash));
    }

    [Fact]
    public void Required_text_and_name_lengths_are_enforced()
    {
        var maxName = new string('a', 100);
        var maxNickname = new string('a', 30);
        var user = new User(maxName, maxName, maxNickname, "ada@example.com", Hash);

        Assert.Equal(maxNickname, user.DisplayName);
        Assert.Throws<ArgumentException>("firstName", () => new User(" ", "Lovelace", null, "ada@example.com", Hash));
        Assert.Throws<ArgumentException>("lastName", () => new User("Ada", "", null, "ada@example.com", Hash));
        Assert.Throws<ArgumentException>("firstName", () => new User(maxName + "a", "Lovelace", null, "ada@example.com", Hash));
        Assert.Throws<ArgumentException>("lastName", () => new User("Ada", maxName + "a", null, "ada@example.com", Hash));
        Assert.Throws<ArgumentException>("nickname", () => new User("Ada", "Lovelace", maxNickname + "a", "ada@example.com", Hash));
        Assert.Throws<ArgumentException>("passwordHash", () => new User("Ada", "Lovelace", null, "ada@example.com", " "));
    }
}
