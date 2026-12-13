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
using Pace.Application.Dashboard;
using Pace.Application.Expenses;
using Pace.Application.Finances;
using Pace.Application.Incomes;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;
using Pace.Infrastructure.Security;

namespace Pace.Tests;

public sealed class MySqlIncomeTests
{
    private const string Route = "/api/incomes";
    private const string DashboardRoute = "/api/dashboard/summary";
    private const string Password = "fictional income fixture passphrase";

    [RegistrationMySqlFact]
    public async Task Income_routes_preserve_isolation_idempotency_history_and_dashboard_spending()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(IncomesController).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        builder.Configuration["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Jwt:Issuer"] = "income-tests";
        builder.Configuration["Jwt:Audience"] = "income-test-api";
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
            var incomeCategory = await db.FinancialCategories.AsNoTracking()
                .FirstAsync(category => category.IsSystem && category.Type == FinancialCategory.Income);
            var expenseCategory = await db.FinancialCategories.AsNoTracking()
                .FirstAsync(category => category.IsSystem && category.Type == FinancialCategory.Expense);
            var first = await AddAccount();
            var second = await AddAccount();
            var firstId = ids[0];
            var secondId = ids[1];
            using var other = app.GetTestClient();
            other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", second.AccessToken);
            var date = new DateOnly(2026, 12, 9);
            var input = new CreateIncomeRequest(Guid.NewGuid(), incomeCategory.Id, 17.25m, "USD", date,
                "card", "  Lunch  ", "Fixture 100%_");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(Route, input)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(DashboardRoute)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/transactions")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/finances/summary")).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "invalid-token");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(DashboardRoute)).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", first.AccessToken);
            using var timezone = await client.PutAsJsonAsync("/api/users/me/preferences/timezone", new { timezone = "America/New_York" });
            timezone.EnsureSuccessStatusCode();
            var owned = new FinancialCategory(firstId, "Fixture custom", "income", "tag", "#123456", DateTime.UtcNow);
            var foreign = new FinancialCategory(secondId, "Fixture foreign", "income", "tag", "#123456", DateTime.UtcNow);
            db.FinancialCategories.AddRange(owned, foreign);
            await db.SaveChangesAsync();

            foreach (var invalid in new[]
            {
                input with { IncomeDate = date.AddDays(1) }, input with { Amount = 0 },
                input with { Amount = 1.001m }, input with { Currency = "usd" }, input with { PaymentMethod = "unknown" },
                input with { CategoryId = foreign.Id }, input with { CategoryId = expenseCategory.Id },
                input with { ClientSubmissionId = Guid.Empty }, input with { IncomeDate = default }
            })
                Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Route, invalid)).StatusCode);

            using var correspondingExpense = await client.PostAsJsonAsync("/api/expenses",
                new CreateExpenseRequest(input.ClientSubmissionId, expenseCategory.Id, 3.45m, "NGN", date, "cash", null, null));
            Assert.Equal(HttpStatusCode.Created, correspondingExpense.StatusCode);
            var simultaneous = await Task.WhenAll(client.PostAsJsonAsync(Route, input), client.PostAsJsonAsync(Route, input));
            var created = Assert.Single(simultaneous, result => result.StatusCode == HttpStatusCode.Created);
            var replay = Assert.Single(simultaneous, result => result.StatusCode == HttpStatusCode.OK);
            var receipt = (await created.Content.ReadFromJsonAsync<IncomeResponse>())!;
            Assert.Equal(receipt, await replay.Content.ReadFromJsonAsync<IncomeResponse>());
            Assert.Equal("Lunch", receipt.Description);
            Assert.EndsWith($"/{receipt.Id}", created.Headers.Location!.ToString(), StringComparison.Ordinal);
            Assert.Equal(1, await db.Incomes.CountAsync(row => row.UserId == firstId));
            var dashboard = (await client.GetFromJsonAsync<DashboardSummaryResponse>(DashboardRoute))!;
            Assert.Equal("3.45", dashboard.Today.Spent);
            Assert.Equal("3.45", dashboard.Week[^1].Spent);
            Assert.False(dashboard.Today.OtherCurrenciesPresent);
            Assert.Single(dashboard.RecentExpenses);
            var resource = $"{Route}/{receipt.Id}";
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Route, input with { Amount = 20 })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(resource)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(resource)).StatusCode);
            Assert.Equal(HttpStatusCode.Created, (await other.PostAsJsonAsync(Route, input)).StatusCode);

            var update = new UpdateIncomeRequest(owned.Id, 25.50m, date, "cash", "Updated lunch", "Fixture 100%_");
            Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(resource, update)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(resource, input)).StatusCode);
            using var preference = await client.PutAsJsonAsync("/api/users/me/preferences/currency", new { currency = "CAD" });
            preference.EnsureSuccessStatusCode();
            var changed = await (await client.PutAsJsonAsync(resource, update)).Content.ReadFromJsonAsync<IncomeResponse>();
            Assert.Equal(("USD", 25.50m, owned.Id), (changed!.Currency, changed.Amount, changed.Category.Id));
            using var archive = await client.PatchAsync($"/api/categories/{owned.Id}/archive", null);
            archive.EnsureSuccessStatusCode();
            Assert.True((await client.GetFromJsonAsync<IncomeResponse>(resource))!.Category.IsArchived);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(resource, update)).StatusCode);
            var updatedReplay = await (await client.PostAsJsonAsync(Route, input)).Content.ReadFromJsonAsync<IncomeResponse>();
            Assert.Equal(25.50m, updatedReplay!.Amount);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Route,
                input with { ClientSubmissionId = Guid.NewGuid(), CategoryId = owned.Id })).StatusCode);

            using var timezoneChange = await client.PutAsJsonAsync("/api/users/me/preferences/timezone", new { timezone = "Africa/Lagos" });
            timezoneChange.EnsureSuccessStatusCode();
            var preserved = (await client.GetFromJsonAsync<IncomeResponse>(resource))!;
            Assert.Equal(("USD", date), (preserved.Currency, preserved.IncomeDate));

            var secondInput = input with { ClientSubmissionId = Guid.NewGuid(), IncomeDate = date.AddDays(-1), Notes = "Fixture 100xy" };
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(Route, secondInput)).StatusCode);
            var firstPage = (await client.GetFromJsonAsync<IncomePage>($"{Route}?pageSize=1"))!;
            Assert.Equal((1, 1, 2L), (firstPage.Page, firstPage.PageSize, firstPage.TotalCount));
            Assert.Equal(receipt.Id, Assert.Single(firstPage.Items).Id);
            Assert.NotEqual(receipt.Id, Assert.Single((await client.GetFromJsonAsync<IncomePage>($"{Route}?page=2&pageSize=1"))!.Items).Id);
            Assert.Equal(receipt.Id, Assert.Single((await client.GetFromJsonAsync<IncomePage>(
                $"{Route}?from=2026-12-09&to=2026-12-09&categoryId={owned.Id}&currency=USD&paymentMethod=cash&search=100%25_"))!.Items).Id);
            Assert.Single((await client.GetFromJsonAsync<IncomePage>($"{Route}?search=100%25_"))!.Items);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Route}?pageSize=101")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Route}?from=2026-12-10&to=2026-12-09")).StatusCode);

            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(resource)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(resource)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(resource)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Route, input)).StatusCode);
            Assert.NotNull((await db.Incomes.AsNoTracking().SingleAsync(row => row.Id == receipt.Id)).DeletedAt);
            Assert.Single((await client.GetFromJsonAsync<IncomePage>(Route))!.Items);

            var dated = new CreateIncomeRequest(Guid.NewGuid(), incomeCategory.Id, 10.25m, "USD", date, "cash", null, null)
                { SourceName = "  Fictional Payer  " };
            using var funded = await client.PostAsJsonAsync(Route, dated);
            Assert.Equal(HttpStatusCode.Created, funded.StatusCode);
            var source = (await funded.Content.ReadFromJsonAsync<IncomeResponse>())!;
            Assert.Equal("Fictional Payer", source.SourceName);
            Assert.Equal($"{incomeCategory.Name} from Fictional Payer", source.Label);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(Route, dated with { SourceName = "Fictional Payer" })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Route, dated with { SourceName = null })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Route, dated with
                { ClientSubmissionId = Guid.NewGuid(), SourceName = new string('a', 101) })).StatusCode);
            var sourcePath = $"{Route}/{source.Id}/summary";
            var allocation = new CreateExpenseRequest(Guid.NewGuid(), expenseCategory.Id, 12.50m, "USD", date, "cash", "Allocated", null)
                { IncomeSourceId = source.Id };
            Assert.Equal(HttpStatusCode.BadRequest, (await other.PostAsJsonAsync("/api/expenses", allocation)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/expenses", allocation with { Currency = "NGN" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/expenses", allocation with { ExpenseDate = date.AddDays(-1) })).StatusCode);
            using var assigned = await client.PostAsJsonAsync("/api/expenses", allocation);
            Assert.Equal(HttpStatusCode.Created, assigned.StatusCode);
            var allocated = (await assigned.Content.ReadFromJsonAsync<ExpenseResponse>())!;
            Assert.Equal(source.Id, allocated.IncomeSourceId);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/expenses", allocation)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/expenses", allocation with { IncomeSourceId = null })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{Route}/{source.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Route}/{source.Id}",
                new UpdateIncomeRequest(incomeCategory.Id, 10.25m, date.AddDays(1), "cash", null, null))).StatusCode);
            using var legacyIncome = await client.PutAsJsonAsync($"{Route}/{source.Id}",
                new { categoryId = incomeCategory.Id, amount = 10.25m, incomeDate = date, paymentMethod = "cash" });
            Assert.Equal("Fictional Payer", (await legacyIncome.Content.ReadFromJsonAsync<IncomeResponse>())!.SourceName);
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(sourcePath)).StatusCode);
            var balance = (await client.GetFromJsonAsync<IncomeSourceSummary>(sourcePath))!;
            Assert.Equal(("10.25", "12.50", "-2.25", 1L), (balance.IncomeAmount, balance.AllocatedSpent, balance.Remaining, balance.ExpenseCount));
            var sources = (await client.GetFromJsonAsync<FinancialPage<IncomeSourceSummary>>($"{Route}/sources?currency=USD&pageSize=1"))!;
            Assert.Equal(2, sources.TotalCount);
            Assert.Equal(balance, Assert.Single(sources.Items));
            var selected = (await client.GetFromJsonAsync<DashboardSummaryResponse>($"{DashboardRoute}?incomeSourceId={source.Id}"))!;
            Assert.Equal(balance, selected.SelectedIncomeSource);
            Assert.Equal("0.00", selected.Today.Spent);
            Assert.Contains(selected.RecentExpenses, row => row.Id == allocated.Id && row.IncomeSourceId == source.Id);
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{DashboardRoute}?incomeSourceId={source.Id}")).StatusCode);

            var history = (await client.GetFromJsonAsync<FinancialPage<TransactionResponse>>("/api/transactions?search=Fictional%20Payer&pageSize=1"))!;
            Assert.Equal(2, history.TotalCount);
            Assert.Equal("expense", Assert.Single(history.Items).Type);
            var next = (await client.GetFromJsonAsync<FinancialPage<TransactionResponse>>("/api/transactions?search=Fictional%20Payer&page=2&pageSize=1"))!;
            Assert.Equal("Fictional Payer", Assert.Single(next.Items).SourceName);
            var match = (await client.GetFromJsonAsync<FinancialPage<TransactionResponse>>(
                $"/api/transactions?type=expense&incomeSourceId={source.Id}&currency=USD&paymentMethod=cash&categoryId={expenseCategory.Id}&from=2026-12-09&to=2026-12-09"))!;
            Assert.Equal(balance.Label, Assert.Single(match.Items).IncomeSourceLabel);
            Assert.Empty((await other.GetFromJsonAsync<FinancialPage<TransactionResponse>>($"/api/transactions?incomeSourceId={source.Id}"))!.Items);

            const string filter = "?from=2026-12-09&to=2026-12-09&currency=USD";
            var finance = (await client.GetFromJsonAsync<FinancialSummary>("/api/finances/summary" + filter))!;
            Assert.Equal(("10.25", "12.50", "-2.25", true), (finance.TotalIncome, finance.TotalExpenses, finance.NetRecordedAmount, finance.OtherCurrenciesPresent));
            var categories = (await client.GetFromJsonAsync<CategoryFinancialSummary>("/api/finances/categories/summary" + filter + "&type=income"))!;
            Assert.Equal(100m, Assert.Single(categories.Items).Percentage);
            Assert.Empty((await client.GetFromJsonAsync<CategoryFinancialSummary>("/api/finances/categories/summary?currency=ZAR"))!.Items);
            var trend = (await client.GetFromJsonAsync<FinancialTrends>("/api/finances/trends?from=2026-12-09&to=2026-12-10&currency=USD"))!;
            Assert.Equal(new[] { "-2.25", "0.00" }, trend.Items.Select(item => item.NetRecordedAmount));
            var monthly = (await client.GetFromJsonAsync<FinancialTrends>("/api/finances/trends?from=2026-11-01&to=2026-12-09&currency=USD&interval=month"))!;
            Assert.Equal(2, monthly.Items.Count);
            Assert.Equal("0.00", monthly.Items[0].TotalIncome);
            Assert.Equal("27.50", monthly.Items[1].TotalIncome);

            var expensePath = $"/api/expenses/{allocated.Id}";
            var legacyUpdate = new { categoryId = expenseCategory.Id, amount = 11.50m, expenseDate = date, paymentMethod = "cash" };
            using var legacy = await client.PutAsJsonAsync(expensePath, legacyUpdate);
            Assert.Equal(source.Id, (await legacy.Content.ReadFromJsonAsync<ExpenseResponse>())!.IncomeSourceId);
            var retained = Assert.Single((await client.GetFromJsonAsync<IncomePage>($"{Route}?from=2026-12-09"))!.Items);
            Assert.Equal("Fictional Payer", retained.SourceName);
            var secondSource = (await client.GetFromJsonAsync<IncomePage>($"{Route}?to=2026-12-08"))!.Items.Single();
            var moved = new UpdateExpenseRequest(expenseCategory.Id, 11.50m, date, "cash", null, null) { IncomeSourceId = secondSource.Id };
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(expensePath, moved)).StatusCode);
            Assert.Equal("0.00", (await client.GetFromJsonAsync<IncomeSourceSummary>(sourcePath))!.AllocatedSpent);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(expensePath, moved with { IncomeSourceId = null })).StatusCode);
            Assert.Null((await client.GetFromJsonAsync<ExpenseResponse>(expensePath))!.IncomeSourceId);

            var race = await Task.WhenAll(client.DeleteAsync($"{Route}/{source.Id}"),
                client.PostAsJsonAsync("/api/expenses", allocation with { ClientSubmissionId = Guid.NewGuid() }));
            if (race[0].StatusCode == HttpStatusCode.NoContent)
                Assert.Equal(HttpStatusCode.BadRequest, race[1].StatusCode);
            else
            {
                Assert.Equal(HttpStatusCode.Conflict, race[0].StatusCode);
                Assert.Equal(HttpStatusCode.Created, race[1].StatusCode);
                var raced = (await race[1].Content.ReadFromJsonAsync<ExpenseResponse>())!;
                Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/expenses/{raced.Id}")).StatusCode);
                Assert.Equal("0.00", (await client.GetFromJsonAsync<IncomeSourceSummary>(sourcePath))!.AllocatedSpent);
            }

            var activeSession = await db.UserSessions.AsNoTracking().SingleAsync(row => row.UserId == firstId);
            var activeTime = clock.GetUtcNow();
            var expiredClock = new VerificationTestClock();
            expiredClock.Advance(DateTimeOffset.UtcNow.AddHours(-1) - expiredClock.GetUtcNow());
            var expired = new JwtAccessTokenService(builder.Configuration, expiredClock).Create(firstId, activeSession.Id);
            using var expiredRequest = new HttpRequestMessage(HttpMethod.Get, Route);
            expiredRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", expired.AccessToken);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(expiredRequest)).StatusCode);

            clock.Advance(new DateTimeOffset(activeSession.ExpiresAt, TimeSpan.Zero) - activeTime);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Route)).StatusCode);
            clock.Advance(activeTime - clock.GetUtcNow());
            await scope.ServiceProvider.GetRequiredService<SessionService>().LogoutAsync(first.RefreshToken, default);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Route)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/finances/trends")).StatusCode);
        }
        finally
        {
            foreach (var id in ids)
            {
                await db.Expenses.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.Incomes.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.FinancialCategories.Where(row => row.UserId == id).ExecuteDeleteAsync();
                await db.Users.Where(row => row.Id == id).ExecuteDeleteAsync();
            }
        }

        async Task<TokenResponse> AddAccount()
        {
            var email = $"income-fixture-{Guid.NewGuid():N}@example.invalid";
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
