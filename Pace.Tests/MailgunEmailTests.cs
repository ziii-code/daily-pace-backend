using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MimeKit;
using Pace.Application.Accounts;
using Pace.Infrastructure;
using Pace.Infrastructure.Email;
using Pace.Infrastructure.Email.Outbox;

namespace Pace.Tests;

public sealed class MailgunEmailTests
{
    private const string Key = "test-mailgun-key";
    private const string Domain = "mg.example.invalid";
    private const string From = "Daily Pace <sender@mg.example.invalid>";
    private const string To = "recipient@example.invalid";

    [Theory]
    [InlineData(HttpStatusCode.OK, "Accepted")]
    [InlineData(HttpStatusCode.Forbidden, "Pause")]
    [InlineData(HttpStatusCode.BadRequest, "Permanent")]
    [InlineData(HttpStatusCode.TooManyRequests, "Retry")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "Retry")]
    [InlineData(HttpStatusCode.BadGateway, "Ambiguous")]
    [InlineData(HttpStatusCode.GatewayTimeout, "Ambiguous")]
    [InlineData(null, "Ambiguous")]
    public async Task Outbox_classifies_submissions_without_replaying(HttpStatusCode? status, string expected)
    {
        var fake = new FakeTransport("api.mailgun.net", status);
        using var services = CreateServices("US", fake);
        using var scope = services.CreateScope();
        var transport = new EmailTransport(scope.ServiceProvider.GetRequiredService<AccountEmailSender>());
        var row = new OutgoingEmail { Purpose = EmailPurpose.Verification };
        var result = await transport.SendAsync(row, new EmailPayload(To, "test", "123456"), default);
        Assert.Equal(expected, result.Kind.ToString());
        Assert.Equal(row.Id.ToString("N"), Assert.Single(fake.Messages)["v:delivery_id"]);
    }

    [Theory]
    [InlineData("US", "api.mailgun.net")]
    [InlineData("eu", "api.eu.mailgun.net")]
    [InlineData("AU", "api.au.mailgun.net")]
    public async Task Sends_all_account_messages_over_regional_https(string region, string host)
    {
        var transport = new FakeTransport(host, HttpStatusCode.OK);
        using var services = CreateServices(region, transport);
        using var scope = services.CreateScope();
        var verification = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        var recovery = scope.ServiceProvider.GetRequiredService<IPasswordRecoveryEmailSender>();
        Assert.Same(verification, recovery);

        Assert.True(await verification.SendVerificationAsync(To, "<Fixture>", "012345", default));
        Assert.True(await verification.SendVerificationAsync(To, "<Fixture>", "654321", default));
        Assert.True(await recovery.SendResetCodeAsync(To, "<Fixture>", "123456", default));
        Assert.True(await recovery.SendPasswordChangedAsync(To, "<Fixture>", default));

        Assert.Equal(4, transport.Messages.Count);
        foreach (var message in transport.Messages)
        {
            var sender = MailboxAddress.Parse(message["from"]);
            Assert.Equal("Daily Pace", sender.Name);
            Assert.Equal("sender@mg.example.invalid", sender.Address);
            Assert.Equal(To, message["to"]);
            Assert.Contains("&lt;Fixture&gt;", message["html"]);
        }
        for (var index = 0; index < 3; index++)
        {
            var code = new[] { "012345", "654321", "123456" }[index];
            Assert.Contains(code, transport.Messages[index]["text"]);
            Assert.Contains(code, transport.Messages[index]["html"]);
        }
        var changed = transport.Messages[3];
        Assert.Contains("password was changed", changed["subject"]);
        Assert.DoesNotMatch(@"\b[0-9]{6}\b", changed["text"]);
        Assert.DoesNotMatch(@"\b[0-9]{6}\b", changed["html"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(null)]
    public async Task Delivery_failure_does_not_log_credentials_or_email_content(HttpStatusCode? status)
    {
        var transport = new FakeTransport("api.mailgun.net", status);
        var logs = new CapturedLogs();
        using var services = CreateServices("US", transport, logs);
        using var scope = services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();

        Assert.False(await sender.SendVerificationAsync(To, "Fixture", "012345", default));
        Assert.Single(transport.Messages);
        var entry = Assert.Single(logs.Messages);
        Assert.Contains(status is null ? "delivery failed" : $"HTTP status {(int)status}", entry);
        Assert.DoesNotContain(Key, entry);
        Assert.DoesNotContain(BasicValue(), entry);
        Assert.DoesNotContain("012345", entry);
        Assert.DoesNotContain(To, entry);
    }

    [Theory]
    [InlineData("ApiKey", null)]
    [InlineData("ApiKey", "invalid key")]
    [InlineData("Domain", null)]
    [InlineData("Domain", "https://mg.example.invalid/messages")]
    [InlineData("Domain", "127.0.0.1")]
    [InlineData("Domain", "mg..example.invalid")]
    [InlineData("Region", null)]
    [InlineData("Region", "https://example.invalid")]
    [InlineData("From", null)]
    [InlineData("From", "invalid")]
    [InlineData("From", "sender@example.invalid\r\nBcc: hidden@example.invalid")]
    public void Invalid_configuration_fails_without_echoing_values(string setting, string? value)
    {
        var values = Settings("US");
        values[$"EmailVerification:Mailgun:{setting}"] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var error = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddEmailVerification(configuration, development: false));
        Assert.Contains($"EmailVerification:Mailgun:{setting}", error.Message);
        Assert.DoesNotContain(Key, error.Message);
        if (value is not null)
            Assert.DoesNotContain(value, error.Message, StringComparison.Ordinal);
    }

    private static Dictionary<string, string?> Settings(string region) => new()
    {
        ["EmailVerification:Provider"] = "Mailgun",
        ["EmailVerification:Mailgun:ApiKey"] = Key,
        ["EmailVerification:Mailgun:Domain"] = Domain,
        ["EmailVerification:Mailgun:Region"] = region,
        ["EmailVerification:Mailgun:From"] = From
    };

    private static ServiceProvider CreateServices(string region, FakeTransport transport, CapturedLogs? logs = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging =>
        {
            if (logs is not null)
                logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs);
        });
        services.AddEmailVerification(new ConfigurationBuilder().AddInMemoryCollection(Settings(region)).Build(), false);
        services.AddHttpClient("DailyPace.Mailgun").ConfigurePrimaryHttpMessageHandler(() => transport);
        return services.BuildServiceProvider();
    }

    private static string BasicValue() => Convert.ToBase64String(Encoding.ASCII.GetBytes($"api:{Key}"));

    private sealed class FakeTransport(string host, HttpStatusCode? status) : HttpMessageHandler
    {
        public List<Dictionary<string, string>> Messages { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"https://{host}/v3/{Domain}/messages", request.RequestUri?.AbsoluteUri);
            Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
            Assert.Equal(BasicValue(), request.Headers.Authorization?.Parameter);
            var multipart = Assert.IsType<MultipartFormDataContent>(request.Content);
            var fields = new Dictionary<string, string>();
            foreach (var part in multipart)
                fields.Add(part.Headers.ContentDisposition!.Name!.Trim('"'), await part.ReadAsStringAsync(cancellationToken));
            Messages.Add(fields);
            var sensitiveDetail = $"{Key} {BasicValue()} 012345 {To}";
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
