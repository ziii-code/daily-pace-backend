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
