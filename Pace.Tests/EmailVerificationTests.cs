using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Pace.Api;
using Pace.Api.Controllers;
using Pace.Application.Accounts;
using Pace.Domain.Entities;

namespace Pace.Tests;

public sealed class EmailVerificationTests
{
    private const string Email = "person@example.invalid";
    private readonly VerificationTestClock clock = new();
    private readonly CapturingEmailSender sender = new();
    private readonly User user = new("Test", "Account", null, Email, "test-hash");
    private readonly List<EmailVerificationCode> challenges = [];

    [Fact]
    public async Task Existing_account_can_request_and_use_a_code_once()
    {
        var service = CreateService();
        await service.IssueAsync(Email.ToUpperInvariant(), true, default);
        var code = Assert.Single(sender.Codes);
        Assert.Matches("^[0-9]{6}$", code);
        Assert.True(await service.VerifyAsync(Email, code, default));
        Assert.True(user.IsEmailVerified);
        Assert.NotNull(Assert.Single(challenges).UsedAt);
        Assert.False(await service.VerifyAsync(Email, code, default));
        await service.IssueAsync(Email, true, default);
        await service.IssueAsync("unknown@example.invalid", true, default);
        Assert.Single(sender.Codes);
    }

    [Fact]
    public async Task Wrong_attempts_lock_the_code_and_expiration_is_enforced()
    {
        var service = CreateService();
        await service.IssueAsync(Email, false, default);
        var code = Assert.Single(sender.Codes);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.False(await service.VerifyAsync(Email, code == "000000" ? "000001" : "000000", default));
        }
        Assert.Equal(5, challenges[0].AttemptCount);
        Assert.False(await service.VerifyAsync(Email, code, default));
        clock.Advance(TimeSpan.FromMinutes(1));
        await service.IssueAsync(Email, true, default);
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.False(await service.VerifyAsync(Email, sender.Codes.Last(), default));
        Assert.False(user.IsEmailVerified);
    }

    [Fact]
    public async Task Failed_delivery_can_recover_after_cooldown_and_resends_are_limited()
    {
        var service = CreateService();
        sender.FailDelivery = true;
        await service.IssueAsync(Email, false, default);
        await service.IssueAsync(Email, true, default);
        Assert.Single(challenges);
        Assert.Empty(sender.Codes);
        sender.FailDelivery = false;
        for (var resend = 0; resend < 6; resend++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            await service.IssueAsync(Email, true, default);
        }
        Assert.Equal(5, sender.Codes.Count);
        Assert.NotNull(challenges[0].InvalidatedAt);
        Assert.False(await service.VerifyAsync(Email, sender.Codes.First(), default));
        Assert.True(await service.VerifyAsync(Email, sender.Codes.Last(), default));
    }

    private EmailVerificationService CreateService() =>
        new(new TestStore(user, challenges), new TestProtector(), sender, clock);

    [Fact]
    public async Task Api_rejection_and_resend_responses_omit_secrets_and_account_status()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers();
        await using var provider = services.BuildServiceProvider();
        using var queue = new VerificationResendQueue(
            provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<VerificationResendQueue>.Instance);
        var service = CreateService();
        await service.IssueAsync(Email, true, default);
        var issuedCode = Assert.Single(sender.Codes);
        var wrongCode = issuedCode == "000000" ? "000001" : "000000";
        var controller = new AuthController(null!, service, queue)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = provider }
            }
        };

        var invalid = Assert.IsAssignableFrom<ObjectResult>(await controller.VerifyEmail(
            new VerifyEmailRequest { Email = Email, Code = wrongCode }, default));
        var errors = Assert.IsType<ValidationProblemDetails>(invalid.Value);
        Assert.True(errors.Errors.Values.SelectMany(messages => messages)
            .SequenceEqual(["The verification code is invalid or unavailable."]));
        var payload = JsonSerializer.Serialize(errors.Errors);
        Assert.False(payload.Contains(issuedCode, StringComparison.Ordinal) ||
            payload.Contains(wrongCode, StringComparison.Ordinal) ||
            payload.Contains(Convert.ToBase64String(challenges[0].CodeHash), StringComparison.Ordinal));

        var known = Assert.IsType<AcceptedResult>(controller.ResendVerification(
            new ResendVerificationRequest { Email = Email }).Result);
        var unknown = Assert.IsType<AcceptedResult>(controller.ResendVerification(
            new ResendVerificationRequest { Email = "unknown@example.invalid" }).Result);
        Assert.Equal(known.Value, unknown.Value);
    }

    private sealed class TestStore(User user, List<EmailVerificationCode> challenges) : IEmailVerificationStore
    {
        public Task<bool> UpdateAccountAsync(string email, DateTime since,
            Func<User, List<EmailVerificationCode>, bool> update, CancellationToken cancellationToken) =>
            Task.FromResult(email == user.NormalizedEmail && !user.IsEmailVerified && update(user, challenges));
    }

    private sealed class TestProtector : IVerificationCodeProtector
    {
        private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
        public bool IsConfigured => true;
        public byte[] Digest(Guid userId, Guid challengeId, string code) =>
            HMACSHA256.HashData(key, Encoding.ASCII.GetBytes($"{userId:N}:{challengeId:N}:{code}"));
    }
}

internal sealed class VerificationTestClock : TimeProvider
{
    private DateTimeOffset now = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan amount) => now += amount;
}

internal sealed class CapturingEmailSender : IEmailSender
{
    public System.Collections.Concurrent.ConcurrentQueue<string> Codes { get; } = new();
    public bool FailDelivery { get; set; }

    public Task<bool> SendVerificationAsync(string email, string displayName, string code, CancellationToken cancellationToken)
    {
        if (!FailDelivery)
        {
            Codes.Enqueue(code);
        }
        return Task.FromResult(!FailDelivery);
    }
}
