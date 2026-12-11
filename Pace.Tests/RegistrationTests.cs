using Pace.Application.Accounts;
using Pace.Domain.Entities;

namespace Pace.Tests;

public sealed class RegistrationTests
{
    private const string Password = " example password ";

    [Theory]
    [InlineData(null, "Ada")]
    [InlineData("  ", "Ada")]
    [InlineData(" Countess ", "Countess")]
    public async Task Valid_registration_persists_an_unverified_account(string? nickname, string displayName)
    {
        var store = new RecordingStore();
        var hasher = new RecordingHasher();
        var result = await new RegistrationService(store, hasher).RegisterAsync(new RegistrationRequest
        {
            FirstName = " Ada ",
            LastName = " Lovelace ",
            Nickname = nickname,
            Email = " Ada@Example.com ",
            Password = Password,
            ConfirmPassword = Password
        });

        var response = Assert.IsType<RegistrationResponse>(result.Account);
        Assert.Equal(displayName, response.DisplayName);
        Assert.Equal("Ada@Example.com", response.Email);
        Assert.False(response.IsEmailVerified);
        Assert.Equal(Password, hasher.ReceivedPassword);
        var user = Assert.IsType<User>(store.AddedUser);
        Assert.Equal(response.Id, user.Id);
        Assert.Equal("ADA@EXAMPLE.COM", user.NormalizedEmail);
        Assert.Equal("test-hash", user.PasswordHash);
    }

    [Theory]
    [InlineData(null, "Lovelace", null, "ada@example.com", Password, Password, "FirstName")]
    [InlineData("   ", "Lovelace", null, "ada@example.com", Password, Password, "FirstName")]
    [InlineData("Ada", null, null, "ada@example.com", Password, Password, "LastName")]
    [InlineData("Ada", "Lovelace", null, null, Password, Password, "Email")]
    [InlineData("Ada", "Lovelace", null, "invalid-email", Password, Password, "Email")]
    [InlineData("Ada", "Lovelace", null, "ada@example.com", null, Password, "Password")]
    [InlineData("Ada", "Lovelace", null, "ada@example.com", "short", "short", "Password")]
    [InlineData("Ada", "Lovelace", null, "ada@example.com", Password, "example password", "ConfirmPassword")]
    [InlineData("Ada", "Lovelace", null, "ada@example.com", Password, null, "ConfirmPassword")]
    [InlineData("Ada", "Lovelace", "0123456789012345678901234567890", "ada@example.com", Password, Password, "Nickname")]
    public async Task Invalid_registration_stops_before_hashing_or_persistence(
        string? firstName, string? lastName, string? nickname, string? email, string? password,
        string? confirmation, string field)
    {
        var store = new RecordingStore();
        var hasher = new RecordingHasher();
        var result = await new RegistrationService(store, hasher).RegisterAsync(new RegistrationRequest
        {
            FirstName = firstName,
            LastName = lastName,
            Nickname = nickname,
            Email = email,
            Password = password,
            ConfirmPassword = confirmation
        });

        Assert.Contains(field, result.Errors!.Keys);
        Assert.Null(result.Account);
        Assert.Null(hasher.ReceivedPassword);
        Assert.Null(store.AddedUser);
    }

    [Fact]
    public async Task A_duplicate_store_result_becomes_an_email_conflict()
    {
        var result = await new RegistrationService(new RecordingStore(false), new RecordingHasher())
            .RegisterAsync(new RegistrationRequest
            {
                FirstName = "Ada",
                LastName = "Lovelace",
                Email = "ada@example.com",
                Password = Password,
                ConfirmPassword = Password
            });

        Assert.True(result.EmailConflict);
        Assert.Null(result.Account);
    }

    private sealed class RecordingStore(bool canAdd = true) : IUserRegistrationStore
    {
        public User? AddedUser { get; private set; }

        public Task<bool> TryAddAsync(User user, CancellationToken cancellationToken)
        {
            AddedUser = user;
            return Task.FromResult(canAdd);
        }
    }

    private sealed class RecordingHasher : IRegistrationPasswordHasher
    {
        public string? ReceivedPassword { get; private set; }

        public string Hash(string email, string password)
        {
            ReceivedPassword = password;
            return "test-hash";
        }
    }
}
