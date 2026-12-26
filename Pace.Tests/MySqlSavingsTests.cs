using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using Pace.Api.Authentication;
using Pace.Api.Controllers;
using Pace.Application.Accounts;
using Pace.Application.Dashboard;
using Pace.Application.Finances;
using Pace.Application.Savings;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;

namespace Pace.Tests;

public sealed class MySqlSavingsTests
{
    private const string Plans = "/api/savings/plans";
    private const string Dashboard = "/api/dashboard/summary";
    private const string Password = "fictional savings fixture passphrase";
    private const string Origin = "https://daily-pace.vercel.app";

    [RegistrationMySqlFact]
    public async Task Savings_remain_independent_and_use_owned_idempotent_records_across_hosts()
    {
        var database = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(database.Server is "127.0.0.1" or "::1" &&
            database.ConnectionProtocol == MySqlConnectionProtocol.Tcp && database.Database == "pace_registration_test");
        var clock = new VerificationTestClock();
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await using var first = await StartAsync(database.ConnectionString, clock, key);
        await using var second = await StartAsync(database.ConnectionString, clock, key);
        await using var scope = first.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var accounts = new List<RegistrationResponse>();
        using var jwt = first.GetTestClient();
        using var tab = second.GetTestClient();
        using var outsider = second.GetTestClient();
        using var browser = second.GetTestClient();
        browser.BaseAddress = new Uri(Origin);
        var today = new DateOnly(2026, 12, 10);
        try
        {
            using var unauthorized = await jwt.GetAsync(Plans);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
            var owner = await CreateAccountAsync();
            var other = await CreateAccountAsync();
            await AuthorizeAsync(jwt, owner);
            tab.DefaultRequestHeaders.Authorization = jwt.DefaultRequestHeaders.Authorization;
            await AuthorizeAsync(outsider, other);
            var before = await Get<DashboardSummaryResponse>(jwt, Dashboard);
            Assert.Null(before.Savings);
            var financial = await jwt.GetStringAsync("/api/finances/summary?from=2026-12-01&to=2026-12-10&currency=NGN");
            var request = new CreateSavingsPlanRequest(Guid.NewGuid(), "target_based", "  Laptop  ", "NGN",
                today.AddDays(-4), "daily", 30, today.AddDays(1), 10, 3);
            using var missing = await jwt.PostAsJsonAsync(Plans, request with { TargetAmount = null });
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            using var invalidAmount = await jwt.PostAsJsonAsync(Plans, request with { TargetAmount = 10.001m });
            Assert.Equal(HttpStatusCode.BadRequest, invalidAmount.StatusCode);
            using var invalidDate = await jwt.PostAsJsonAsync(Plans, request with { TargetDate = request.StartDate.AddDays(-1) });
            Assert.Equal(HttpStatusCode.BadRequest, invalidDate.StatusCode);
            foreach (var invalid in new[] { request with { Currency = "USDx" }, request with { Type = "other" },
                         request with { Frequency = "yearly" }, request with { InitialSavedAmount = -1m },
                         request with { TargetAmount = Pace.Domain.Entities.TransactionRules.MaxAmount + 1m } })
            {
                using var rejected = await jwt.PostAsJsonAsync(Plans, invalid);
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            }
            using var extra = await jwt.PostAsJsonAsync(Plans, new
            {
                request.ClientSubmissionId, request.Type, request.Name, request.Currency, request.StartDate,
                request.Frequency, request.TargetAmount, fundingSourceId = Guid.NewGuid()
            });
            Assert.Equal(HttpStatusCode.BadRequest, extra.StatusCode);

            var plan = await RaceCreate<SavingsPlanResponse>(Plans, request);
            var path = $"{Plans}/{plan.Id}";
            var contributions = path + "/contributions";
            Assert.Equal(("Laptop", "3.00", "3.00", 0L, "13.50"), (plan.Name, plan.InitialSavedAmount,
                plan.TotalSaved, plan.ContributionCount, plan.SuggestedContribution));
            Assert.Equal(("pending", "missed", "19:00"), (plan.Reminder.CurrentPeriod!.Outcome,
                plan.Reminder.LastClosedPeriod!.Outcome, plan.Reminder.LocalTime));
            using var conflicting = await jwt.PostAsJsonAsync(Plans, request with { Name = "Tablet" });
            Assert.Equal(HttpStatusCode.Conflict, conflicting.StatusCode);
            foreach (var inaccessible in new[] { path, contributions, path + "/calendar" })
            {
                using var denied = await outsider.GetAsync(inaccessible);
                Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            }
            Assert.Empty((await Get<FinancialPage<SavingsPlanResponse>>(outsider, Plans)).Items);
            using var future = await jwt.PostAsJsonAsync(contributions, new CreateSavingsContributionRequest(Guid.NewGuid(), 1, today.AddDays(1)));
            using var earlier = await jwt.PostAsJsonAsync(contributions, new CreateSavingsContributionRequest(Guid.NewGuid(), 1, request.StartDate.AddDays(-1)));
            Assert.Equal(HttpStatusCode.BadRequest, future.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, earlier.StatusCode);

            var deposit = new CreateSavingsContributionRequest(Guid.NewGuid(), 4, today.AddDays(-1));
            var one = await RaceCreate<SavingsContributionResponse>(contributions, deposit);
            using var different = await tab.PostAsJsonAsync(contributions, deposit with { Amount = 5 });
            Assert.Equal(HttpStatusCode.Conflict, different.StatusCode);
            var history = await Get<FinancialPage<SavingsContributionResponse>>(tab, contributions + "?pageSize=1");
            Assert.Equal(one.Id, Assert.Single(history.Items).Id);
            var two = deposit with { ClientSubmissionId = Guid.NewGuid(), Amount = 6 };
            var three = deposit with { ClientSubmissionId = Guid.NewGuid(), Amount = 2 };
            await Task.WhenAll(Create<SavingsContributionResponse>(jwt, contributions, two),
                Create<SavingsContributionResponse>(tab, contributions, three));
            history = await Get<FinancialPage<SavingsContributionResponse>>(jwt, contributions + "?from=2026-12-09&to=2026-12-09&page=2&pageSize=2");
            Assert.Equal(3, history.TotalCount);
            Assert.Single(history.Items);
            var grid = await Get<SavingsCalendarResponse>(jwt, path + "/calendar?from=2026-12-08&to=2026-12-12");
            Assert.Equal(new[] { "missed", "exceeded", "pending", "upcoming" }, grid.Periods.Select(row => row.Outcome));
            Assert.Equal("12.00", grid.Days.Single(row => row.Date == today.AddDays(-1)).Saved);
            using var bounds = await jwt.GetAsync(path + "/calendar?from=2026-01-01&to=2026-12-31");
            Assert.Equal(HttpStatusCode.BadRequest, bounds.StatusCode);

            var general = await Create<SavingsPlanResponse>(jwt, Plans, request with
            {
                ClientSubmissionId = Guid.NewGuid(), Type = "general", Currency = "USD", Name = "Flexible fixture",
                Frequency = "flexible", TargetAmount = null, TargetDate = null, InitialSavedAmount = null
            });
            Assert.Equal(("general", "unscheduled", (string?)null, (decimal?)null),
                (general.Type, general.Reminder.State, general.RemainingToTarget, general.ProgressPercent));
            var emptyGeneral = await Create<SavingsPlanResponse>(jwt, Plans, request with
            {
                ClientSubmissionId = Guid.NewGuid(), Type = "general", TargetAmount = null, TargetDate = null,
                ExpectedContributionAmount = null, InitialSavedAmount = null, Name = "General fixture"
            });
            Assert.Equal("0.00", emptyGeneral.TotalSaved);
            var baseline = await Create<SavingsPlanResponse>(jwt, Plans, request with
            {
                ClientSubmissionId = Guid.NewGuid(), Type = "general", TargetAmount = 10, TargetDate = null,
                InitialSavedAmount = 11
            });
            Assert.Equal(("completed", "11.00", 0L, 110m), (baseline.Status, baseline.TotalSaved, baseline.ContributionCount, baseline.ProgressPercent));
            var undated = await Create<SavingsPlanResponse>(jwt, Plans, request with
            {
                ClientSubmissionId = Guid.NewGuid(), TargetDate = null, ExpectedContributionAmount = null
            });
            Assert.Null(undated.SuggestedContribution);
            var inbox = (await Get<FinancialNotificationPage>(jwt, "/api/notifications")).Items;
            Assert.Equal(new int?[] { 25, 50 }, inbox.Where(n => n.SavingsPlanId == plan.Id)
                .Select(n => n.Milestone).Order());
            Assert.Single(inbox, n => n.SavingsPlanId == baseline.Id && n.Kind == "savings_completed");
            Assert.Empty((await Get<FinancialNotificationPage>(outsider, "/api/notifications")).Items);
            var maximum = await Create<SavingsPlanResponse>(jwt, Plans, request with
            {
                ClientSubmissionId = Guid.NewGuid(), Type = "general", Currency = "ZAR", TargetAmount = null,
                TargetDate = null, InitialSavedAmount = Pace.Domain.Entities.TransactionRules.MaxAmount - 1
            });
            var maximumRoute = $"{Plans}/{maximum.Id}/contributions";
            await Create<SavingsContributionResponse>(jwt, maximumRoute, new CreateSavingsContributionRequest(Guid.NewGuid(), 1m, today));
            using var overflow = await jwt.PostAsJsonAsync(maximumRoute, new CreateSavingsContributionRequest(Guid.NewGuid(), 0.01m, today));
            Assert.Equal(HttpStatusCode.Conflict, overflow.StatusCode);

            using var webLogin = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/web-session")
            {
                Headers = { { "Origin", Origin } },
                Content = JsonContent.Create(new { owner.Email, password = Password })
            });
            webLogin.EnsureSuccessStatusCode();
            browser.DefaultRequestHeaders.Add("Cookie", Assert.Single(webLogin.Headers.GetValues("Set-Cookie")).Split(';')[0]);
            browser.DefaultRequestHeaders.Add("Origin", Origin);
            using var noCsrf = await browser.PutAsJsonAsync(path + "/reminder-time", new UpdateSavingsReminderRequest("18:30"));
            Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
            browser.DefaultRequestHeaders.Add("X-CSRF-Token",
                (await webLogin.Content.ReadFromJsonAsync<BrowserSessionResponse>())!.CsrfToken);
            using var reminderEdit = await browser.PutAsJsonAsync(path + "/reminder-time", new UpdateSavingsReminderRequest("18:30"));
            reminderEdit.EnsureSuccessStatusCode();
            Assert.Equal("18:30", (await reminderEdit.Content.ReadFromJsonAsync<SavingsReminder>())!.LocalTime);
            using var earlierReminder = await browser.PutAsJsonAsync(path + "/reminder-time", new UpdateSavingsReminderRequest("00:30"));
            earlierReminder.EnsureSuccessStatusCode();
            Assert.True((await earlierReminder.Content.ReadFromJsonAsync<SavingsReminder>())!.EligibleNow);
            var preferences = await db.UserPreferences.SingleAsync(row => row.UserId == owner.Id);
            preferences.SetNotifications(preferences.GetNotifications() with { SavingsGoalReminder = false }, clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();
            var suppressed = (await Get<SavingsPlanResponse>(tab, path)).Reminder;
            Assert.True(suppressed.Enabled);
            Assert.False(suppressed.AllowedByPreferences);
            Assert.False(suppressed.EligibleNow);
            preferences.SetNotifications(preferences.GetNotifications() with { SavingsGoalReminder = true }, clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();

            clock.Advance(TimeSpan.FromDays(2));
            Assert.Equal("overdue", (await Get<SavingsPlanResponse>(jwt, path)).Status);
            var late = new CreateSavingsContributionRequest(Guid.NewGuid(), 20, today.AddDays(2));
            await Create<SavingsContributionResponse>(browser, contributions, late);
            var completed = await Get<SavingsPlanResponse>(tab, path);
            Assert.Equal(("completed_late", "35.00", "0.00", true), (completed.Status,
                completed.TotalSaved, completed.RemainingToTarget, completed.CompletedLate));
            Assert.False(completed.Reminder.EligibleNow);
            Assert.Null(completed.Reminder.DueAt);
            using var replay = await tab.PostAsJsonAsync(contributions, late);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            var progress = (await Get<FinancialNotificationPage>(jwt, "/api/notifications")).Items
                .Where(n => n.SavingsPlanId == plan.Id).ToArray();
            Assert.Single(progress, n => n.Kind == "savings_completed");
            Assert.Equal(new int?[] { 25, 50, 75, 100 }, progress.Select(n => n.Milestone).Order());
            using var finished = await jwt.PostAsJsonAsync(contributions, late with { ClientSubmissionId = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.Conflict, finished.StatusCode);
            var saved = await Get<FinancialPage<SavingsPlanResponse>>(jwt, Plans + "?status=completed_late&currency=NGN");
            Assert.Equal(plan.Id, Assert.Single(saved.Items).Id);
            var overview = await Get<SavingsOverview>(jwt, "/api/savings/summary?currency=USD");
            Assert.Equal(("0.00", 1, true), (overview.TotalSaved, overview.PlanCount, overview.OtherCurrenciesPresent));
            var after = await Get<DashboardSummaryResponse>(jwt, Dashboard);
            Assert.Equal(before.Today, after.Today);
            Assert.Equal(before.FundsSummary, after.FundsSummary);
            Assert.Null(after.Streak);
            Assert.Null(after.PaceScore);
            Assert.Null(after.ActiveBudget);
            Assert.Equal("49.00", after.Savings!.TotalSaved);
            Assert.Empty((await Get<FinancialPage<TransactionResponse>>(jwt, "/api/transactions")).Items);
            Assert.Equal(financial, await jwt.GetStringAsync("/api/finances/summary?from=2026-12-01&to=2026-12-10&currency=NGN"));

            using var timezone = await jwt.PutAsJsonAsync("/api/users/me/preferences/timezone", new { timezone = "America/New_York" });
            timezone.EnsureSuccessStatusCode();
            var shifted = await Get<SavingsPlanResponse>(jwt, path);
            Assert.Equal(completed.CompletedOn, shifted.CompletedOn);
            Assert.Equal("America/New_York", shifted.Reminder.Timezone);
            Assert.Equal("NGN", shifted.Currency);
            Assert.Equal(late.ContributionDate, (await Get<FinancialPage<SavingsContributionResponse>>(tab,
                contributions + "?pageSize=1")).Items[0].ContributionDate);
            using var logout = await jwt.PostAsync("/api/auth/logout-all", null);
            logout.EnsureSuccessStatusCode();
            using var revoked = await browser.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);

            async Task<T> RaceCreate<T>(string route, object payload)
            {
                var responses = await Task.WhenAll(jwt.PostAsJsonAsync(route, payload), tab.PostAsJsonAsync(route, payload));
                try
                {
                    var inserted = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
                    Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
                    return (await inserted.Content.ReadFromJsonAsync<T>())!;
                }
                finally
                {
                    foreach (var response in responses)
                        response.Dispose();
                }
            }
        }
        finally
        {
            foreach (var account in accounts)
            {
                await db.FinancialNotifications.Where(row => row.UserId == account.Id).ExecuteDeleteAsync();
                await db.SavingsContributions.Where(row => row.UserId == account.Id).ExecuteDeleteAsync();
                await db.SavingsPlans.Where(row => row.UserId == account.Id).ExecuteDeleteAsync();
                await db.Users.Where(row => row.Id == account.Id).ExecuteDeleteAsync();
            }
        }

        async Task<RegistrationResponse> CreateAccountAsync()
        {
            var result = await scope.ServiceProvider.GetRequiredService<RegistrationService>().RegisterAsync(new()
            {
                Email = $"savings-{Guid.NewGuid():N}@example.invalid", FirstName = "Rowan", LastName = "Fable",
                Password = Password, ConfirmPassword = Password
            });
            var profile = result.Account!;
            accounts.Add(profile);
            var user = await db.Users.SingleAsync(row => row.Id == profile.Id);
            user.VerifyEmail(clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();
            return profile;
        }
    }

    private static async Task AuthorizeAsync(HttpClient client, RegistrationResponse account)
    {
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { account.Email, password = Password });
        login.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new("Bearer", (await login.Content.ReadFromJsonAsync<TokenResponse>())!.AccessToken);
    }

    private static async Task<T> Create<T>(HttpClient client, string route, object body)
    {
        using var response = await client.PostAsJsonAsync(route, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<T> Get<T>(HttpClient client, string route) => (await client.GetFromJsonAsync<T>(route))!;

    private static async Task<WebApplication> StartAsync(string database, TimeProvider clock, string key)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(SavingsController).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        builder.Configuration["Jwt:SigningKey"] = key;
        builder.Configuration["Jwt:Issuer"] = "savings-tests";
        builder.Configuration["Jwt:Audience"] = "savings-test-api";
        builder.Services.AddControllers();
        builder.Services.AddInfrastructure(database);
        builder.Services.AddSingleton(clock);
        builder.Services.AddScoped<RegistrationService>();
        builder.Services.AddPaceAuthentication(builder.Configuration);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }
}
