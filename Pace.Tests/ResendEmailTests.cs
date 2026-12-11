using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MimeKit;
using Pace.Application.Accounts;
using Pace.Infrastructure;

namespace Pace.Tests;

public sealed class ResendEmailTests
{
    private const string FakeApiKey = "re_test-placeholder";
    private const string From = "Daily Pace <sender@example.invalid>";
    private const string To = "recipient@example.invalid";

    [Fact]
    public async Task Sends_verification_recovery_and_notification_through_existing_interfaces()
    {
        var transport = new FakeTransport(HttpStatusCode.OK);
        using var provider = CreateServices(transport);
        using var scope = provider.CreateScope();
        var verification = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        var recovery = scope.ServiceProvider.GetRequiredService<IPasswordRecoveryEmailSender>();
        Assert.Same(verification, recovery);

        Assert.True(await verification.SendVerificationAsync(To, "<Test>", "012345", default));
        Assert.True(await verification.SendVerificationAsync(To, "<Test>", "654321", default));
        Assert.True(await recovery.SendResetCodeAsync(To, "<Test>", "123456", default));
        Assert.True(await recovery.SendPasswordChangedAsync(To, "<Test>", default));

        Assert.Equal(4, transport.Messages.Count);
        foreach (var message in transport.Messages)
        {
            var sender = MailboxAddress.Parse(message.GetProperty("from").GetString()!);
            Assert.Equal("Daily Pace", sender.Name);
            Assert.Equal("sender@example.invalid", sender.Address);
            Assert.Equal(To, message.GetProperty("to")[0].GetString());
            Assert.Contains("&lt;Test&gt;", message.GetProperty("html").GetString());
        }
        Assert.Contains("012345", transport.Messages[0].GetProperty("text").GetString());
        Assert.Contains("654321", transport.Messages[1].GetProperty("text").GetString());
        Assert.Contains("123456", transport.Messages[2].GetProperty("text").GetString());
        Assert.Contains("password was changed", transport.Messages[3].GetProperty("subject").GetString());
        Assert.DoesNotContain("123456", transport.Messages[3].GetProperty("text").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(null)]
    public async Task Returns_false_on_provider_rejection_or_transport_failure(HttpStatusCode? status)
    {
        var transport = new FakeTransport(status);
        var logs = new CapturedLogs();
        using var provider = CreateServices(transport, logs);
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();

        Assert.False(await sender.SendVerificationAsync(To, "Test", "012345", default));
        Assert.Single(transport.Messages);
        Assert.NotEmpty(logs.Messages);
        Assert.All(logs.Messages, message =>
        {
            Assert.DoesNotContain(FakeApiKey, message);
            Assert.DoesNotContain("012345", message);
            Assert.DoesNotContain(To, message);
        });
    }

    [Theory]
    [InlineData("Unknown", FakeApiKey, From, "EmailVerification:Provider")]
    [InlineData("Resend", null, From, "EmailVerification:Resend:ApiKey")]
    [InlineData("Resend", "invalid value", From, "EmailVerification:Resend:ApiKey")]
    [InlineData("Resend", FakeApiKey, null, "EmailVerification:Resend:From")]
    [InlineData("Resend", FakeApiKey, "invalid", "EmailVerification:Resend:From")]
    public void Rejects_invalid_configuration(string provider, string? key, string? from, string setting)
    {
        var services = new ServiceCollection();
        var error = Assert.Throws<InvalidOperationException>(() =>
            services.AddEmailVerification(Configuration(provider, key, from), development: false));
        Assert.Contains(setting, error.Message);
        Assert.DoesNotContain(FakeApiKey, error.Message);
    }

    [Fact]
    public void Defaults_to_existing_smtp_provider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEmailVerification(Configuration(null, null, null), development: true);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Equal("SmtpEmailSender", scope.ServiceProvider.GetRequiredService<IEmailSender>().GetType().Name);
    }

    private static ServiceProvider CreateServices(FakeTransport transport, CapturedLogs? logs = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging =>
        {
            if (logs is not null)
            {
                logging.AddProvider(logs);
            }
        });
        services.AddEmailVerification(Configuration("Resend", FakeApiKey, From), development: false);
        services.AddHttpClient("DailyPace.Resend").ConfigurePrimaryHttpMessageHandler(() => transport);
        return services.BuildServiceProvider();
    }

    private static IConfiguration Configuration(string? provider, string? key, string? from) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EmailVerification:Provider"] = provider,
            ["EmailVerification:Resend:ApiKey"] = key,
            ["EmailVerification:Resend:From"] = from
        }).Build();

    private sealed class FakeTransport(HttpStatusCode? status) : HttpMessageHandler
    {
        public List<JsonElement> Messages { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.resend.com/emails", request.RequestUri?.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(FakeApiKey, request.Headers.Authorization?.Parameter);
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Messages.Add(document.RootElement.Clone());
            var sensitiveDetail = $"{FakeApiKey} 012345 {To}";
            return status is { } result
                ? new HttpResponseMessage(result) { Content = new StringContent(sensitiveDetail) }
                : throw new HttpRequestException(sensitiveDetail);
        }
    }

    private sealed class CapturedLogs : ILoggerProvider, ILogger
    {
        public List<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Dispose() { }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add($"{formatter(state, exception)} {exception}");
    }
}
