using System.Net;
using System.Net.Http.Headers;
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
using Pace.Application.Budgets;
using Pace.Application.Dashboard;
using Pace.Application.Expenses;
using Pace.Application.Finances;
using Pace.Application.Incomes;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;
using Pace.Infrastructure.Security;

namespace Pace.Tests;

public sealed class MySqlSpendingPlanTests
{
    private const string Route = "/api/budgets";
    private const string DashboardRoute = "/api/dashboard/summary";
    private const string Password = "fictional budget fixture passphrase";

    [RegistrationMySqlFact]
    public async Task Budgets_allowances_and_dashboard_keep_effective_targets_and_account_isolation()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(SpendingPlanController).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        builder.Configuration["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Jwt:Issuer"] = "budget-tests";
        builder.Configuration["Jwt:Audience"] = "budget-test-api";
        builder.Services.AddControllers();
        builder.Services.AddInfrastructure(connection.ConnectionString);
        var clock = new VerificationTestClock();
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddScoped<RegistrationService>();
        builder.Services.AddPaceAuthentication(builder.Configuration);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        using var client = app.GetTestClient();
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var ids = new List<Guid>();
        try
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/budgets")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/allowances/today")).StatusCode);
            var first = await AddAccount();
            var second = await AddAccount();
            var firstId = ids[0];
            using var other = app.GetTestClient();
            other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", second.AccessToken);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", first.AccessToken);
            var expenseCategory = await db.FinancialCategories.AsNoTracking()
                .FirstAsync(row => row.IsSystem && row.Type == FinancialCategory.Expense);
            var incomeCategory = await db.FinancialCategories.AsNoTracking()
                .FirstAsync(row => row.IsSystem && row.Type == FinancialCategory.Income);
            var date = new DateOnly(2026, 12, 10);
            var automatic = new SetAllowanceRequest("automatic", "NGN", null, true);
            Assert.Equal("none", (await Today()).Mode);
            Assert.Null((await Today()).DailyLimit);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync("/api/allowances/settings", automatic)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/allowances/settings",
                new SetAllowanceRequest("none", "NGN", 100, true))).StatusCode);

            var expenseRequest = new CreateExpenseRequest(Guid.NewGuid(), expenseCategory.Id, 12m, "NGN", date, "cash", null, null);
            using var expenseWrite = await client.PostAsJsonAsync("/api/expenses", expenseRequest);
            Assert.Equal(HttpStatusCode.Created, expenseWrite.StatusCode);
            var expense = (await expenseWrite.Content.ReadFromJsonAsync<ExpenseResponse>())!;
            Assert.Equal("12.00", (await Today()).Spent);

            var budgetRequest = new CreateBudgetRequest(Guid.NewGuid(), "2026-12", "NGN", 232m);
            var race = await Task.WhenAll(client.PostAsJsonAsync(Route, budgetRequest), client.PostAsJsonAsync(Route, budgetRequest));
            var budget = (await Assert.Single(race, response => response.StatusCode == HttpStatusCode.Created)
                .Content.ReadFromJsonAsync<BudgetResponse>())!;
            Assert.Single(race, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Equal(("active", "232.00", "12.00", "220.00"), (budget.Status, budget.Amount, budget.Spent, budget.Remaining));
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Route, budgetRequest with { ClientSubmissionId = Guid.NewGuid() })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Route, budgetRequest with { Amount = 234m })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Route, budgetRequest with
                { ClientSubmissionId = Guid.NewGuid(), Month = "2026-11" })).StatusCode);
            Assert.Empty((await other.GetFromJsonAsync<BudgetPage>(Route))!.Items);
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Route}/{budget.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"{Route}/{budget.Id}")).StatusCode);
            var listed = (await client.GetFromJsonAsync<BudgetPage>($"{Route}?month=2026-12&currency=NGN&pageSize=1"))!;
            Assert.Equal(budget.Id, Assert.Single(listed.Items).Id);

            using var setup = await client.PutAsJsonAsync("/api/allowances/settings", automatic);
            setup.EnsureSuccessStatusCode();
            var initial = (await setup.Content.ReadFromJsonAsync<AllowanceSettingsResponse>())!;
            Assert.Equal(date, initial.Current.EffectiveOn);
            Assert.Null(initial.Pending);
            var allowance = await Today();
            Assert.Equal(("10.00", "10.00", "-2.00"), (allowance.BaseAllowance, allowance.DailyLimit, allowance.Remaining));
            var income = (await (await client.PostAsJsonAsync("/api/incomes", new CreateIncomeRequest(Guid.NewGuid(),
                incomeCategory.Id, 50m, "USD", date, "cash", "Fixture source", null))).Content.ReadFromJsonAsync<IncomeResponse>())!;
            using var allocated = await client.PostAsJsonAsync("/api/expenses", new CreateExpenseRequest(Guid.NewGuid(),
                expenseCategory.Id, 5m, "USD", date, "cash", null, null) { IncomeSourceId = income.Id });
            allocated.EnsureSuccessStatusCode();
            var dashboard = (await client.GetFromJsonAsync<DashboardSummaryResponse>($"{DashboardRoute}?incomeSourceId={income.Id}"))!;
            Assert.Equal("NGN", dashboard.SummaryCurrency);
            Assert.Equal("45.00", dashboard.SelectedIncomeSource!.Remaining);
            Assert.Equal((allowance.DailyLimit, allowance.Spent, allowance.Remaining),
                (dashboard.Today.DailyLimit, dashboard.Today.Spent, dashboard.Today.Remaining));
            Assert.True(dashboard.Today.OtherCurrenciesPresent);
            Assert.Equal(new DashboardPace("over_limit", 120m, 100m), dashboard.Today.Pace);

            using var edit = await client.PutAsJsonAsync($"{Route}/{budget.Id}", new UpdateBudgetRequest(452m));
            edit.EnsureSuccessStatusCode();
            var scheduled = (await edit.Content.ReadFromJsonAsync<BudgetResponse>())!;
            Assert.Equal("232.00", scheduled.Amount);
            Assert.Equal(new PendingBudgetAmount("452.00", date.AddDays(1)), scheduled.Pending);
            Assert.Equal("10.00", (await Today()).DailyLimit);
            clock.Advance(TimeSpan.FromDays(1));
            Assert.Equal("20.96", (await Today()).DailyLimit);
            var history = (await client.GetFromJsonAsync<AllowanceHistory>("/api/allowances/history?from=2026-12-10&to=2026-12-11"))!;
            Assert.Equal(new[] { "10.00", "20.96" }, history.Items.Select(row => row.BaseAllowance));

            using var correction = await client.PutAsJsonAsync($"/api/expenses/{expense.Id}",
                new UpdateExpenseRequest(expenseCategory.Id, 8m, date, "cash", null, null));
            correction.EnsureSuccessStatusCode();
            Assert.Equal("20.96", (await Today()).BaseAllowance);
            Assert.Equal("8.00", (await client.GetFromJsonAsync<BudgetResponse>($"{Route}/{budget.Id}"))!.Spent);
            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/expenses/{expense.Id}")).StatusCode);
            Assert.Equal("0.00", (await client.GetFromJsonAsync<BudgetResponse>($"{Route}/{budget.Id}"))!.Spent);

            var manual = new SetAllowanceRequest("manual", "USD", 5m, true);
            var pending = (await (await client.PutAsJsonAsync("/api/allowances/settings", manual))
                .Content.ReadFromJsonAsync<AllowanceSettingsResponse>())!;
            Assert.Equal("automatic", pending.Current.Mode);
            Assert.Equal(date.AddDays(2), pending.Pending!.EffectiveOn);
            Assert.Equal("NGN", (await Today()).Currency);
            clock.Advance(TimeSpan.FromDays(1));
            Assert.Equal(("USD", "5.00"), ((await Today()).Currency, (await Today()).DailyLimit));
            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Route}/{budget.Id}")).StatusCode);
            Assert.Equal("archived", (await client.GetFromJsonAsync<BudgetResponse>($"{Route}/{budget.Id}"))!.Status);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Route, budgetRequest)).StatusCode);

            var digest = (await client.GetFromJsonAsync<AllowanceHistory>("/api/allowances/history?from=2026-12-10&to=2026-12-12&currency=NGN"))!;
            Assert.Equal(new string?[] { "10.00", "20.96", null }, digest.Items.Select(row => row.DailyLimit));
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/allowances/history?from=2026-01-01")).StatusCode);
            using var timezone = await client.PutAsJsonAsync("/api/users/me/preferences/timezone", new { timezone = "America/New_York" });
            timezone.EnsureSuccessStatusCode();
            Assert.Equal(date.AddDays(1), (await Today()).LocalDate);

            const string confirmation = "/api/dashboard/no-spend-days/today";
            const string sync = "/api/notifications/sync";
            const string notifications = "/api/notifications";
            using var otherSetup = await other.PutAsJsonAsync("/api/allowances/settings", new SetAllowanceRequest("manual", "NGN", 10m, false));
            otherSetup.EnsureSuccessStatusCode();
            await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
            {
                using var response = await other.PostAsync(confirmation, null);
                response.EnsureSuccessStatusCode();
                var confirmed = (await response.Content.ReadFromJsonAsync<NoSpendConfirmation>())!;
                Assert.Equal(1, confirmed.Streak.Days);
                Assert.True(confirmed.Streak.TodayQualified);
            }));
            Assert.Equal(1, await db.NoSpendDays.CountAsync(row => row.UserId == ids[1]));
            var otherDate = (await other.GetFromJsonAsync<DashboardSummaryResponse>(DashboardRoute))!.LocalDate;
            using var trackedExpense = await other.PostAsJsonAsync("/api/expenses", new CreateExpenseRequest(Guid.NewGuid(),
                expenseCategory.Id, 8m, "NGN", otherDate, "cash", null, null));
            trackedExpense.EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsync(confirmation, null)).StatusCode);
            Assert.Equal("daily_approaching", Assert.Single(
                (await other.GetFromJsonAsync<FinancialNotificationPage>(notifications))!.Items).Kind);
            Task<int[]> ConcurrentSync() => Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
            {
                using var response = await other.PostAsync(sync, null);
                response.EnsureSuccessStatusCode();
                return (await response.Content.ReadFromJsonAsync<NotificationSync>())!.Created;
            }));
            Assert.All(await ConcurrentSync(), created => Assert.Equal(0, created));
            var feed = (await other.GetFromJsonAsync<FinancialNotificationPage>(notifications + "?unreadOnly=true"))!;
            var alert = Assert.Single(feed.Items);
            Assert.Equal("daily_approaching", alert.Kind);
            var read = $"{notifications}/{alert.Id}/read";
            Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsync(read, null)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await other.PutAsync(read, null)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await other.PutAsync(read, null)).StatusCode);
            Assert.Empty((await other.GetFromJsonAsync<FinancialNotificationPage>(notifications + "?unreadOnly=true"))!.Items);
            var settings = await db.UserPreferences.SingleAsync(row => row.UserId == ids[1]);
            settings.SetNotifications(settings.GetNotifications() with { NotificationsEnabled = false }, clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();
            var record = (await trackedExpense.Content.ReadFromJsonAsync<ExpenseResponse>())!;
            using var changed = await other.PutAsJsonAsync($"/api/expenses/{record.Id}",
                new UpdateExpenseRequest(expenseCategory.Id, 11m, otherDate, "cash", null, null));
            changed.EnsureSuccessStatusCode();
            using var suppressed = await other.PostAsync(sync, null);
            Assert.Equal(0, (await suppressed.Content.ReadFromJsonAsync<NotificationSync>())!.Created);
            Assert.Single((await other.GetFromJsonAsync<FinancialNotificationPage>(notifications))!.Items);
            settings.SetNotifications(settings.GetNotifications() with { NotificationsEnabled = true }, clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();
            Assert.Equal(1, (await ConcurrentSync()).Sum());
            Assert.Equal("daily_exceeded", Assert.Single(
                (await other.GetFromJsonAsync<FinancialNotificationPage>(notifications + "?unreadOnly=true"))!.Items).Kind);
            await VerifyFundedBudgetAsync();

            var session = await db.UserSessions.AsNoTracking().SingleAsync(row => row.UserId == firstId);
            var currentTime = clock.GetUtcNow();
            clock.Advance(new DateTimeOffset(session.ExpiresAt, TimeSpan.Zero) - currentTime);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/allowances/today")).StatusCode);
            clock.Advance(currentTime - clock.GetUtcNow());
            var expiredClock = new VerificationTestClock();
            expiredClock.Advance(DateTimeOffset.UtcNow.AddHours(-1) - expiredClock.GetUtcNow());
            var expiredJwt = new JwtAccessTokenService(builder.Configuration, expiredClock).Create(firstId, session.Id);
            using var expiredRequest = new HttpRequestMessage(HttpMethod.Get, Route);
            expiredRequest.Headers.Authorization = new("Bearer", expiredJwt.AccessToken);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(expiredRequest)).StatusCode);
            await scope.ServiceProvider.GetRequiredService<SessionService>().LogoutAsync(first.RefreshToken, default);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Route)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(sync, null)).StatusCode);
        }
        finally
        {
            foreach (var id in ids)
            {
                await db.NoSpendDays.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.FinancialNotifications.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.SpendingPlanRevisions.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.Expenses.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.MonthlyBudgets.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.OpeningFunds.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.Incomes.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.FinancialCategories.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.Users.Where(row => row.Id == id).ExecuteDeleteAsync();
            }
        }

        async Task<AllowanceDay> Today() => (await client.GetFromJsonAsync<AllowanceDay>("/api/allowances/today"))!;

        async Task VerifyFundedBudgetAsync()
        {
            var account = await AddAccount();
            using var browser = app.GetTestClient();
            browser.DefaultRequestHeaders.Authorization = new("Bearer", account.AccessToken);
            var day = (await browser.GetFromJsonAsync<DashboardSummaryResponse>(DashboardRoute))!.LocalDate;
            var month = day.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
            var incomeCategory = await db.FinancialCategories.AsNoTracking()
                .FirstAsync(row => row.IsSystem && row.Type == FinancialCategory.Income);
            var expenseCategory = await db.FinancialCategories.AsNoTracking()
                .FirstAsync(row => row.IsSystem && row.Type == FinancialCategory.Expense);
            var salary = await AddIncome("Salary", 250000);
            await AddIncome("Allowance", 50000);
            var gift = await AddIncome("Gift", 20000);
            await AddIncome("Freelance", 80000);
            var source = new FundingSource("income", salary.Id);
            var request = new CreateBudgetRequest(Guid.NewGuid(), month, "NGN", 150000)
                { Name = "Living expenses", FundingSource = source };
            var budget = await Post<BudgetResponse>("/api/budgets/funded", request);
            Assert.Equal("100000.00", budget.Funding!.Unallocated);
            using var replay = await browser.PostAsJsonAsync("/api/budgets/funded", request);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using var conflict = await browser.PostAsJsonAsync("/api/budgets/funded", request with { Amount = 150001 });
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            var groceries = await AddExpense(5000, budgetId: budget.Id);
            await AddExpense(2000, budgetId: budget.Id);
            await AddExpense(10000, income: gift.Id);
            await AddExpense(3000, income: salary.Id);
            Assert.Equal(salary.Id, groceries.IncomeSourceId);
            Assert.Equal("budget", groceries.Funding!.Mode);
            var dashboard = (await browser.GetFromJsonAsync<DashboardSummaryResponse>(DashboardRoute))!;
            Assert.Equal(("20000.00", "7000.00", "13000.00", "400000.00"), (dashboard.Today.Spent,
                dashboard.Today.BudgetSpent, dashboard.Today.OutsideBudgetSpent, dashboard.Today.IncomeReceived));
            Assert.Equal("380000.00", dashboard.FundsSummary!.RecordedNet);
            Assert.Equal("143000.00", dashboard.ActiveBudget!.Remaining);
            var position = (await browser.GetFromJsonAsync<FundingBalance>($"/api/funding-sources/income/{salary.Id}"))!;
            Assert.Equal(("240000.00", "143000.00", "97000.00"), (position.Remaining, position.Reserved, position.Unallocated));
            var history = (await browser.GetFromJsonAsync<FinancialPage<TransactionResponse>>($"/api/transactions?incomeSourceId={salary.Id}"))!;
            Assert.Equal(3, history.Items.Count);
            Assert.Equal(2, history.Items.Count(item => item.Funding?.BudgetId == budget.Id));
            using var settings = await browser.PutAsJsonAsync("/api/allowances/settings", new SetAllowanceRequest("automatic", "NGN", null));
            settings.EnsureSuccessStatusCode();
            var allowance = (await browser.GetFromJsonAsync<AllowanceDay>("/api/allowances/today"))!;
            Assert.Equal(("budget", "7000.00"), (allowance.SpendingScope, allowance.Spent));
            using var archive = await browser.DeleteAsync($"/api/budgets/{budget.Id}");
            Assert.Equal(HttpStatusCode.NoContent, archive.StatusCode);
            var released = (await browser.GetFromJsonAsync<FundingBalance>($"/api/funding-sources/income/{salary.Id}"))!;
            Assert.Equal(("240000.00", "0.00"), (released.Unallocated, released.Reserved));
            using var invalid = await browser.PostAsJsonAsync("/api/expenses",
                new CreateExpenseRequest(Guid.NewGuid(), expenseCategory.Id, 1, "NGN", day, "cash", null, null)
                { BudgetId = budget.Id });
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            var opening = await Post<FundingBalance>("/api/opening-funds", new CreateOpeningFunds(Guid.NewGuid(),
                "Cash on hand", "NGN", 10, day));
            await AddExpense(1, openingId: opening.Source.Id);
            var bounds = await Task.WhenAll(new[] { 1, 2 }.Select(async offset =>
                await browser.PostAsJsonAsync("/api/budgets/funded", new CreateBudgetRequest(Guid.NewGuid(),
                    day.AddMonths(offset).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture), "NGN", 8)
                    { Name = "Future budget", FundingSource = opening.Source })));
            Assert.Single(bounds, response => response.StatusCode == HttpStatusCode.Created);
            Assert.Single(bounds, response => response.StatusCode == HttpStatusCode.Conflict);
            dashboard = (await browser.GetFromJsonAsync<DashboardSummaryResponse>(DashboardRoute))!;
            Assert.Equal("400000.00", dashboard.Today.IncomeReceived);
            Assert.Equal("10.00", dashboard.FundsSummary!.OpeningFunds);

            Task<IncomeResponse> AddIncome(string label, decimal amount) => Post<IncomeResponse>("/api/incomes",
                new CreateIncomeRequest(Guid.NewGuid(), incomeCategory.Id, amount, "NGN", day, "cash", label, null));
            Task<ExpenseResponse> AddExpense(decimal amount, Guid? income = null, Guid? openingId = null, Guid? budgetId = null) =>
                Post<ExpenseResponse>("/api/expenses", new CreateExpenseRequest(Guid.NewGuid(), expenseCategory.Id,
                    amount, "NGN", day, "cash", null, null) { IncomeSourceId = income, OpeningFundsId = openingId, BudgetId = budgetId });

            async Task<T> Post<T>(string route, object payload)
            {
                using var response = await browser.PostAsJsonAsync(route, payload);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<T>())!;
            }
        }

        async Task<TokenResponse> AddAccount()
        {
            var email = $"budget-fixture-{Guid.NewGuid():N}@example.invalid";
            var result = await scope.ServiceProvider.GetRequiredService<RegistrationService>().RegisterAsync(new RegistrationRequest
            {
                Email = email, FirstName = "Rowan", LastName = "Fable", Password = Password, ConfirmPassword = Password
            });
            var id = result.Account!.Id;
            ids.Add(id);
            var user = await db.Users.SingleAsync(item => item.Id == id);
            user.VerifyEmail(DateTime.UtcNow);
            await db.SaveChangesAsync();
            var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = email, Password = Password });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
        }
    }

}
