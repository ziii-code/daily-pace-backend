using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using Pace.Api.Authentication;
using Pace.Api.Controllers;
using Pace.Application.Accounts;
using Pace.Application.Dashboard;
using Pace.Application.Expenses;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;
using Pace.Infrastructure.Security;

namespace Pace.Tests;

public sealed class MySqlExpenseTests
{
    private const string Route = "/api/expenses";
    private const string DashboardRoute = "/api/dashboard/summary";
    private const string Password = "fictional expense fixture passphrase";

    [Theory]
    [InlineData("0", false)]
    [InlineData("-1.00", false)]
    [InlineData("0.01", true)]
    [InlineData("1.001", false)]
    [InlineData("9999999999999999.99", true)]
    [InlineData("10000000000000000", false)]
    public void Amount_matches_decimal_column_range_and_scale(string amount, bool valid) =>
        Assert.Equal(valid, Expense.IsValidAmount(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));

    [RegistrationMySqlFact]
    public async Task Expense_routes_enforce_local_dates_ownership_idempotency_and_history()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ExpensesController).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        builder.Configuration["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Jwt:Issuer"] = "expense-tests";
        builder.Configuration["Jwt:Audience"] = "expense-test-api";
        builder.Services.AddControllers();
        builder.Services.AddInfrastructure(connection.ConnectionString);
        var clock = new VerificationTestClock();
        var concurrentRead = new DashboardReadGate();
        builder.Services.ConfigureDbContext<PaceDbContext>(options => options.AddInterceptors(concurrentRead));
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
            var expenseCategory = await db.FinancialCategories.AsNoTracking()
                .FirstAsync(category => category.IsSystem && category.Type == "expense");
            var incomeCategory = await db.FinancialCategories.AsNoTracking()
                .FirstAsync(category => category.IsSystem && category.Type == "income");
            var first = await AddAccount();
            var second = await AddAccount();
            var firstId = ids[0];
            var secondId = ids[1];
            using var other = app.GetTestClient();
            other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", second.AccessToken);
            var date = new DateOnly(2026, 12, 9);
            var input = new CreateExpenseRequest(Guid.NewGuid(), expenseCategory.Id, 17.25m, "USD", date,
                "card", "  Lunch  ", "Fixture 100%_");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(Route, input)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(DashboardRoute)).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "invalid-token");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(DashboardRoute)).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", first.AccessToken);
            var empty = await ReadDashboard();
            Assert.Equal("NGN", empty.SummaryCurrency);
            Assert.Equal("Africa/Lagos", empty.Timezone);
            Assert.Empty(empty.RecentExpenses);
            Assert.Equal("0.00", empty.Today.Spent);
            Assert.Equal(Enumerable.Range(-6, 7).Select(empty.LocalDate.AddDays), empty.Week.Select(day => day.Date));
            Assert.All(empty.Week, day => Assert.Equal("0.00", day.Spent));
            using var timezone = await client.PutAsJsonAsync("/api/users/me/preferences/timezone", new { timezone = "America/New_York" });
            timezone.EnsureSuccessStatusCode();
            var owned = new FinancialCategory(firstId, "Fixture custom", "expense", "tag", "#123456", DateTime.UtcNow);
            var foreign = new FinancialCategory(secondId, "Fixture foreign", "expense", "tag", "#123456", DateTime.UtcNow);
            db.FinancialCategories.AddRange(owned, foreign);
            await db.SaveChangesAsync();

            foreach (var invalid in new[]
            {
                input with { ExpenseDate = date.AddDays(1) }, input with { Amount = 0 },
                input with { Amount = 1.001m }, input with { Currency = "usd" }, input with { PaymentMethod = "unknown" },
                input with { CategoryId = foreign.Id }, input with { CategoryId = incomeCategory.Id },
                input with { ClientSubmissionId = Guid.Empty }, input with { ExpenseDate = default }
            })
                Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Route, invalid)).StatusCode);

            var simultaneous = await Task.WhenAll(client.PostAsJsonAsync(Route, input), client.PostAsJsonAsync(Route, input));
            var created = Assert.Single(simultaneous, result => result.StatusCode == HttpStatusCode.Created);
            var replay = Assert.Single(simultaneous, result => result.StatusCode == HttpStatusCode.OK);
            var receipt = (await created.Content.ReadFromJsonAsync<ExpenseResponse>())!;
            Assert.Equal(receipt, await replay.Content.ReadFromJsonAsync<ExpenseResponse>());
            Assert.Equal("Lunch", receipt.Description);
            Assert.EndsWith($"/{receipt.Id}", created.Headers.Location!.ToString(), StringComparison.Ordinal);
            Assert.Equal(1, await db.Expenses.CountAsync(row => row.UserId == firstId));
            var resource = $"{Route}/{receipt.Id}";
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Route, input with { Amount = 20 })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(resource)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(resource)).StatusCode);
            Assert.Equal(HttpStatusCode.Created, (await other.PostAsJsonAsync(Route, input)).StatusCode);

            var update = new UpdateExpenseRequest(owned.Id, 25.50m, date, "cash", "Updated lunch", "Fixture 100%_");
            Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(resource, update)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(resource, input)).StatusCode);
            using var preference = await client.PutAsJsonAsync("/api/users/me/preferences/currency", new { currency = "CAD" });
            preference.EnsureSuccessStatusCode();
            var changed = await (await client.PutAsJsonAsync(resource, update)).Content.ReadFromJsonAsync<ExpenseResponse>();
            Assert.Equal(("USD", 25.50m, owned.Id), (changed!.Currency, changed.Amount, changed.Category.Id));
            using var archive = await client.PatchAsync($"/api/categories/{owned.Id}/archive", null);
            archive.EnsureSuccessStatusCode();
            Assert.True((await client.GetFromJsonAsync<ExpenseResponse>(resource))!.Category.IsArchived);
            var archivedDashboard = await ReadDashboard();
            Assert.True(archivedDashboard.Today.OtherCurrenciesPresent);
            Assert.Equal("0.00", archivedDashboard.Today.Spent);
            Assert.Equal(new DashboardCategory(owned.Id, owned.Name, owned.Icon, owned.Color, true),
                Assert.Single(archivedDashboard.RecentExpenses).Category);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(resource, update)).StatusCode);
            var updatedReplay = await (await client.PostAsJsonAsync(Route, input)).Content.ReadFromJsonAsync<ExpenseResponse>();
            Assert.Equal(25.50m, updatedReplay!.Amount);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Route,
                input with { ClientSubmissionId = Guid.NewGuid(), CategoryId = owned.Id })).StatusCode);

            var secondInput = input with { ClientSubmissionId = Guid.NewGuid(), ExpenseDate = date.AddDays(-1), Notes = "Fixture 100xy" };
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(Route, secondInput)).StatusCode);
            var firstPage = (await client.GetFromJsonAsync<ExpensePage>($"{Route}?pageSize=1"))!;
            Assert.Equal((1, 1, 2L), (firstPage.Page, firstPage.PageSize, firstPage.TotalCount));
            Assert.Equal(receipt.Id, Assert.Single(firstPage.Items).Id);
            Assert.NotEqual(receipt.Id, Assert.Single((await client.GetFromJsonAsync<ExpensePage>($"{Route}?page=2&pageSize=1"))!.Items).Id);
            Assert.Equal(receipt.Id, Assert.Single((await client.GetFromJsonAsync<ExpensePage>(
                $"{Route}?from=2026-12-09&to=2026-12-09&categoryId={owned.Id}&currency=USD&paymentMethod=cash&search=100%25_"))!.Items).Id);
            Assert.Single((await client.GetFromJsonAsync<ExpensePage>($"{Route}?search=100%25_"))!.Items);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Route}?pageSize=101")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Route}?from=2026-12-10&to=2026-12-09")).StatusCode);

            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(resource)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(resource)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(resource)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Route, input)).StatusCode);
            Assert.NotNull((await db.Expenses.AsNoTracking().SingleAsync(row => row.Id == receipt.Id)).DeletedAt);
            Assert.Single((await client.GetFromJsonAsync<ExpensePage>(Route))!.Items);

            var session = await db.UserSessions.AsNoTracking().SingleAsync(row => row.UserId == firstId);
            var snapshots = scope.ServiceProvider.GetRequiredService<IDashboardSnapshotStore>();
            var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
            var snapshot = Assert.IsType<DashboardSnapshot>(await snapshots.ReadAsync(firstId, session.Id, now, default));
            Assert.Equal("America/New_York", snapshot.Timezone);
            Assert.Equal(date, snapshot.LocalDate);
            Assert.Equal("CAD", snapshot.SummaryCurrency);
            Assert.Empty(snapshot.DayTotals);
            Assert.False(snapshot.OtherCurrenciesPresent);
            Assert.Equal(secondInput.ExpenseDate, Assert.Single(snapshot.RecentExpenses).ExpenseDate);

            using var usd = await client.PutAsJsonAsync("/api/users/me/preferences/currency", new { currency = "USD" });
            usd.EnsureSuccessStatusCode();
            var amounts = new[] { (0.10m, "USD"), (0.20m, "USD"), (9.99m, "CAD"), (0.01m, "USD") };
            var newRows = new List<ExpenseResponse>();
            foreach (var (amount, currency) in amounts)
            {
                using var item = await client.PostAsJsonAsync(Route, input with
                {
                    ClientSubmissionId = Guid.NewGuid(), Amount = amount, Currency = currency,
                    Description = null, Notes = null
                });
                Assert.Equal(HttpStatusCode.Created, item.StatusCode);
                newRows.Add((await item.Content.ReadFromJsonAsync<ExpenseResponse>())!);
            }
            var summary = await ReadDashboard();
            Assert.Equal("0.31", summary.Today.Spent);
            Assert.Equal("17.25", summary.Week[^2].Spent);
            Assert.True(summary.Today.OtherCurrenciesPresent);
            Assert.Equal(newRows.OrderByDescending(row => row.Id.ToString("D"), StringComparer.Ordinal).Select(row => row.Id),
                summary.RecentExpenses.Select(row => row.Id));
            Assert.All(summary.RecentExpenses, row => Assert.Null(row.Description));
            Assert.Contains(summary.RecentExpenses, row => row.Currency == "CAD" && row.Amount == "9.99");
            var otherSnapshot = (await other.GetFromJsonAsync<DashboardSummaryResponse>(DashboardRoute))!;
            Assert.Single(otherSnapshot.RecentExpenses);
            Assert.DoesNotContain(otherSnapshot.RecentExpenses, row => newRows.Any(item => item.Id == row.Id));

            concurrentRead.Arm();
            var pending = ReadDashboard();
            try
            {
                await concurrentRead.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                using var updated = await client.PutAsJsonAsync($"{Route}/{newRows[0].Id}",
                    new UpdateExpenseRequest(expenseCategory.Id, 5.10m, date, "card", null, null));
                updated.EnsureSuccessStatusCode();
            }
            finally
            {
                concurrentRead.Release.TrySetResult();
            }
            var during = await pending;
            Assert.Equal("0.31", during.Today.Spent);
            Assert.Equal("0.10", Assert.Single(during.RecentExpenses, row => row.Id == newRows[0].Id).Amount);
            var after = await ReadDashboard();
            Assert.Equal("5.31", after.Today.Spent);
            Assert.Equal("5.10", Assert.Single(after.RecentExpenses, row => row.Id == newRows[0].Id).Amount);

            clock.Advance(TimeSpan.FromHours(5) - TimeSpan.FromSeconds(1));
            Assert.Equal(date, (await ReadDashboard()).LocalDate);
            clock.Advance(TimeSpan.FromSeconds(1));
            var nextDay = await ReadDashboard();
            Assert.Equal(date.AddDays(1), nextDay.LocalDate);
            Assert.Equal("0.00", nextDay.Today.Spent);
            Assert.False(nextDay.Today.OtherCurrenciesPresent);
            Assert.Equal("5.31", nextDay.Week[^2].Spent);
            Assert.All(nextDay.RecentExpenses, row => Assert.Equal(date, row.ExpenseDate));

            var afterMidnight = clock.GetUtcNow();
            var beforeFallBack = new DateTimeOffset(2026, 11, 1, 5, 59, 59, TimeSpan.Zero);
            clock.Advance(beforeFallBack - afterMidnight);
            var beforeTransition = await ReadDashboard();
            clock.Advance(TimeSpan.FromSeconds(1));
            var afterTransition = await ReadDashboard();
            Assert.Equal(new DateOnly(2026, 11, 1), beforeTransition.LocalDate);
            Assert.Equal(beforeTransition.LocalDate, afterTransition.LocalDate);
            clock.Advance(afterMidnight - clock.GetUtcNow());

            var past = new VerificationTestClock();
            past.Advance(DateTimeOffset.UtcNow.AddHours(-1) - past.GetUtcNow());
            var expiredJwt = new JwtAccessTokenService(builder.Configuration, past).Create(firstId, session.Id);
            using var expiredRequest = new HttpRequestMessage(HttpMethod.Get, DashboardRoute);
            expiredRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", expiredJwt.AccessToken);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(expiredRequest)).StatusCode);

            var otherSession = await db.UserSessions.AsNoTracking().SingleAsync(row => row.UserId == secondId);
            clock.Advance(new DateTimeOffset(otherSession.ExpiresAt, TimeSpan.Zero) - clock.GetUtcNow());
            Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync(DashboardRoute)).StatusCode);
            clock.Advance(afterMidnight - clock.GetUtcNow());
            await scope.ServiceProvider.GetRequiredService<SessionService>().LogoutAsync(first.RefreshToken, default);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Route)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(DashboardRoute)).StatusCode);
            Assert.Null(await snapshots.ReadAsync(firstId, session.Id, now, default));
        }
        finally
        {
            foreach (var id in ids)
            {
                await db.Expenses.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.FinancialCategories.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.Users.Where(row => row.Id == id).ExecuteDeleteAsync();
            }
        }

        async Task<DashboardSummaryResponse> ReadDashboard()
        {
            using var response = await client.GetAsync(DashboardRoute);
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl!.Private);
            Assert.True(response.Headers.CacheControl.NoStore);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = json.RootElement;
            Assert.Equal(new[] { "asOf", "localDate", "timezone", "summaryCurrency", "today", "streak", "paceScore", "week", "recentExpenses", "selectedIncomeSource", "activeBudget", "fundsSummary" },
                root.EnumerateObject().Select(property => property.Name));
            Assert.EndsWith("Z", root.GetProperty("asOf").GetString(), StringComparison.Ordinal);
            Assert.True(root.GetProperty("streak").ValueKind is JsonValueKind.Null or JsonValueKind.Object);
            Assert.Equal(JsonValueKind.Null, root.GetProperty("paceScore").ValueKind);
            foreach (var field in new[] { "dailyLimit", "remaining", "pace" })
                Assert.Equal(JsonValueKind.Null, root.GetProperty("today").GetProperty(field).ValueKind);
            Assert.All(root.GetProperty("week").EnumerateArray(),
                day => Assert.Equal(JsonValueKind.Null, day.GetProperty("dailyLimit").ValueKind));
            foreach (var expense in root.GetProperty("recentExpenses").EnumerateArray())
            {
                Assert.Equal(8, expense.EnumerateObject().Count());
                Assert.EndsWith("Z", expense.GetProperty("createdAt").GetString(), StringComparison.Ordinal);
            }
            var summary = (await response.Content.ReadFromJsonAsync<DashboardSummaryResponse>())!;
            Assert.Equal(7, summary.Week.Count);
            Assert.Equal(summary.Today.Spent, summary.Week[^1].Spent);
            return summary;
        }

        async Task<TokenResponse> AddAccount()
        {
            var email = $"expense-fixture-{Guid.NewGuid():N}@example.invalid";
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

    private sealed class DashboardReadGate : DbCommandInterceptor
    {
        private int armed;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm() => Interlocked.Exchange(ref armed, 1);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("Dashboard recent expenses", StringComparison.Ordinal) &&
                Interlocked.Exchange(ref armed, 0) == 1)
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }
}
