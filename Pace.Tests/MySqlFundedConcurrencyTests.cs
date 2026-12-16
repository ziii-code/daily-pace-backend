using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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

namespace Pace.Tests;

public sealed class MySqlFundedConcurrencyTests
{
    private const string Password = "fictional concurrency fixture passphrase";
    private const string Dashboard = "/api/dashboard/summary";
    private const string Opening = "/api/opening-funds";
    private const string Budgets = "/api/budgets";
    private const string Expenses = "/api/expenses";

    [RegistrationMySqlFact]
    public async Task Financial_writes_serialize_at_the_account_row_across_two_api_hosts()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var clock = new VerificationTestClock();
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var contention = new AccountLockContention();
        await using var firstHost = await StartAsync(connection.ConnectionString, clock, key, contention);
        await using var secondHost = await StartAsync(connection.ConnectionString, clock, key, contention);
        using var first = firstHost.GetTestClient();
        using var second = secondHost.GetTestClient();
        await using var fixture = firstHost.Services.CreateAsyncScope();
        var db = fixture.ServiceProvider.GetRequiredService<PaceDbContext>();
        var email = $"funding-concurrency-{Guid.NewGuid():N}@example.invalid";
        var registration = await fixture.ServiceProvider.GetRequiredService<RegistrationService>().RegisterAsync(new()
        {
            Email = email, FirstName = "Rowan", LastName = "Fable", Password = Password, ConfirmPassword = Password
        });
        var owner = registration.Account!.Id;
        try
        {
            var user = await db.Users.SingleAsync(row => row.Id == owner);
            user.VerifyEmail(clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();
            using var login = await first.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
            login.EnsureSuccessStatusCode();
            var session = (await login.Content.ReadFromJsonAsync<TokenResponse>())!;
            first.DefaultRequestHeaders.Authorization = new("Bearer", session.AccessToken);
            second.DefaultRequestHeaders.Authorization = new("Bearer", session.AccessToken);
            var date = (await Get<DashboardSummaryResponse>(first, Dashboard)).LocalDate;
            var expenseCategory = await db.FinancialCategories.AsNoTracking().FirstAsync(row => row.IsSystem &&
                row.Type == FinancialCategory.Expense);
            var incomeCategory = await db.FinancialCategories.AsNoTracking().FirstAsync(row => row.IsSystem &&
                row.Type == FinancialCategory.Income);

            var cash = await CreateOpening("Cash fixture", "NGN");
            var budget = await Create<BudgetResponse>(first, Budgets + "/funded", Draft(cash.Source, "NGN", 60, date));
            var budgetPath = $"{Budgets}/{budget.Id}";
            var cashPath = $"{Opening}/{cash.Source.Id}";

            using var revisionOrReserve = await Race(
                () => first.PutAsJsonAsync(budgetPath, new { amount = 90 }),
                () => second.PostAsJsonAsync(Budgets + "/funded", Draft(cash.Source, "NGN", 20, date.AddMonths(1))));
            var increased = revisionOrReserve[0].StatusCode == HttpStatusCode.OK;
            Assert.Equal(increased ? HttpStatusCode.Conflict : HttpStatusCode.Created, revisionOrReserve[1].StatusCode);
            if (!increased)
                Assert.Equal(HttpStatusCode.Conflict, revisionOrReserve[0].StatusCode);
            var reserve = increased ? 90m : 80m;
            AssertBalance(await Get<FundingBalance>(second, cashPath), 100, 0, reserve);

            var submission = Charge(10, budget.Id);
            using var duplicate = await Race(
                () => first.PostAsJsonAsync(Expenses, submission),
                () => second.PostAsJsonAsync(Expenses, submission));
            var created = Assert.Single(duplicate.Responses, item => item.StatusCode == HttpStatusCode.Created);
            var replay = Assert.Single(duplicate.Responses, item => item.StatusCode == HttpStatusCode.OK);
            var charged = (await created.Content.ReadFromJsonAsync<ExpenseResponse>())!;
            Assert.Equal(charged.Id, (await replay.Content.ReadFromJsonAsync<ExpenseResponse>())!.Id);
            AssertBalance(await Get<FundingBalance>(second, cashPath), 100, 10, reserve - 10);

            var chargePath = $"{Expenses}/{charged.Id}";
            using var editAndCreate = await Race(
                () => first.PutAsJsonAsync(chargePath, Edit(15)),
                () => second.PostAsJsonAsync(Expenses, Charge(12, budget.Id)));
            Assert.Equal(HttpStatusCode.OK, editAndCreate[0].StatusCode);
            Assert.Equal(HttpStatusCode.Created, editAndCreate[1].StatusCode);
            AssertBalance(await Get<FundingBalance>(first, cashPath), 100, 27, reserve - 27);

            using var editAndDelete = await Race(
                () => first.PutAsJsonAsync(chargePath, Edit(18)),
                () => second.DeleteAsync(chargePath));
            Assert.Contains(editAndDelete[0].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.NotFound });
            Assert.Equal(HttpStatusCode.NoContent, editAndDelete[1].StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await first.GetAsync(chargePath)).StatusCode);
            AssertBalance(await Get<FundingBalance>(second, cashPath), 100, 12, reserve - 12);

            var closing = Race(
                () => first.DeleteAsync(budgetPath),
                () => second.PostAsJsonAsync(Expenses, Charge(6, budget.Id)),
                () => second.PutAsJsonAsync(budgetPath, new { amount = 65 }));
            var snapshotsDuringClose = Task.WhenAll(Enumerable.Range(0, 6).Select(index =>
                Get<DashboardSummaryResponse>(index % 2 == 0 ? first : second, Dashboard)));
            using var close = await closing;
            var snapshots = await snapshotsDuringClose;
            foreach (var snapshot in snapshots)
            {
                var funds = snapshot.FundsSummary!;
                var snapshotSpent = Money(snapshot.Today.Spent);
                Assert.Contains(snapshotSpent, new[] { 12m, 18m });
                Assert.Equal(100 - snapshotSpent, Money(funds.RecordedNet));
                Assert.Equal(Money(funds.SourceRemaining), Money(funds.Reserved) + Money(funds.Unallocated));
                Assert.InRange(Money(funds.Reserved), 0, Money(funds.SourceRemaining));
                if (snapshot.ActiveBudget is { } snapshotBudget)
                {
                    Assert.Equal(snapshot.Today.Spent, snapshotBudget.Spent);
                    Assert.Equal(snapshot.Today.Spent, snapshot.Today.BudgetSpent);
                }
            }
            Assert.Equal(HttpStatusCode.NoContent, close[0].StatusCode);
            Assert.Contains(close[1].StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.BadRequest });
            Assert.Contains(close[2].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            var spent = close[1].StatusCode == HttpStatusCode.Created ? 18m : 12m;
            var survivingReserve = increased ? 0m : 20m;
            AssertBalance(await Get<FundingBalance>(first, cashPath), 100, spent, survivingReserve);
            var closed = await Get<BudgetResponse>(second, budgetPath);
            Assert.Equal("archived", closed.Status);
            Assert.Equal(FinancialAmounts.Format(spent), closed.Spent);
            Assert.Equal("0.00", closed.Reserved);
            var dashboard = await Get<DashboardSummaryResponse>(first, Dashboard);
            Assert.Equal(FinancialAmounts.Format(spent), dashboard.Today.Spent);
            Assert.Equal(FinancialAmounts.Format(100 - spent), dashboard.FundsSummary!.RecordedNet);
            Assert.Equal(FinancialAmounts.Format(100 - spent - survivingReserve), dashboard.FundsSummary.Unallocated);

            var otherCash = await CreateOpening("Correction fixture", "GBP");
            var otherCashPath = $"{Opening}/{otherCash.Source.Id}";
            using var correction = await Race(
                () => first.PutAsJsonAsync(otherCashPath, new UpdateOpeningFunds("Corrected cash", 70, date)),
                () => second.PostAsJsonAsync(Budgets + "/funded", Draft(otherCash.Source, "GBP", 80, date)));
            var corrected = correction[0].StatusCode == HttpStatusCode.OK;
            Assert.Equal(corrected ? HttpStatusCode.Conflict : HttpStatusCode.Created, correction[1].StatusCode);
            if (!corrected)
                Assert.Equal(HttpStatusCode.Conflict, correction[0].StatusCode);
            AssertBalance(await Get<FundingBalance>(second, otherCashPath), corrected ? 70 : 100, 0, corrected ? 0 : 80);

            var thirdCash = await CreateOpening("Archive fixture", "CAD");
            var thirdCashPath = $"{Opening}/{thirdCash.Source.Id}";
            using var archive = await Race(
                () => first.DeleteAsync(thirdCashPath),
                () => second.PostAsJsonAsync(Expenses, Charge(25, currency: "CAD") with { OpeningFundsId = thirdCash.Source.Id }));
            var archived = archive[0].StatusCode == HttpStatusCode.NoContent;
            Assert.Equal(archived ? HttpStatusCode.BadRequest : HttpStatusCode.Created, archive[1].StatusCode);
            if (!archived)
                Assert.Equal(HttpStatusCode.Conflict, archive[0].StatusCode);
            var afterArchive = await Get<FundingBalance>(first, thirdCashPath);
            Assert.Equal(archived, afterArchive.Archived);
            AssertBalance(afterArchive, 100, archived ? 0 : 25, 0);

            var overdrawn = await CreateOpening("Negative balance fixture", "EUR");
            var overdrawnPath = $"{Opening}/{overdrawn.Source.Id}";
            using var expenseAndCorrection = await Race(
                () => first.PutAsJsonAsync(overdrawnPath, new UpdateOpeningFunds("Corrected opening funds", 70, date)),
                () => second.PostAsJsonAsync(Expenses, Charge(80, currency: "EUR") with { OpeningFundsId = overdrawn.Source.Id }));
            Assert.Equal(HttpStatusCode.OK, expenseAndCorrection[0].StatusCode);
            Assert.Equal(HttpStatusCode.Created, expenseAndCorrection[1].StatusCode);
            AssertBalance(await Get<FundingBalance>(second, overdrawnPath), 70, 80, 0);

            var income = await Create<IncomeResponse>(first, "/api/incomes", new CreateIncomeRequest(Guid.NewGuid(),
                incomeCategory.Id, 100, "USD", date, "cash", "Salary fixture", null));
            var source = new FundingSource("income", income.Id);
            var salaryBudget = await Create<BudgetResponse>(first, Budgets + "/funded", Draft(source, "USD", 60, date));
            using var salary = await Race(
                () => first.PutAsJsonAsync($"/api/incomes/{income.Id}", new UpdateIncomeRequest(incomeCategory.Id,
                    65, date, "cash", "Corrected salary", null)),
                () => second.PutAsJsonAsync($"{Budgets}/{salaryBudget.Id}", new { amount = 80 }));
            var salaryCorrected = salary[0].StatusCode == HttpStatusCode.OK;
            Assert.Equal(salaryCorrected ? HttpStatusCode.Conflict : HttpStatusCode.OK, salary[1].StatusCode);
            if (!salaryCorrected)
                Assert.Equal(HttpStatusCode.Conflict, salary[0].StatusCode);
            AssertBalance(await Get<FundingBalance>(second, $"/api/funding-sources/income/{income.Id}"),
                salaryCorrected ? 65 : 100, 0, salaryCorrected ? 60 : 80);

            Task<FundingBalance> CreateOpening(string label, string currency) => Create<FundingBalance>(first, Opening,
                new CreateOpeningFunds(Guid.NewGuid(), label, currency, 100, date));
            CreateFundedBudgetRequest Draft(FundingSource funding, string currency, decimal amount, DateOnly month) =>
                new(Guid.NewGuid(), month.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
                    currency, amount, "Concurrency fixture", funding);
            CreateExpenseRequest Charge(decimal amount, Guid? budgetId = null, string currency = "NGN") =>
                new CreateExpenseRequest(Guid.NewGuid(), expenseCategory.Id, amount, currency, date, "cash", null, null)
                    { BudgetId = budgetId };
            object Edit(decimal amount) => new { categoryId = expenseCategory.Id, amount, expenseDate = date, paymentMethod = "cash" };
        }
        finally
        {
            await db.Expenses.Where(row => row.UserId == owner).ExecuteDeleteAsync();
            await db.SpendingPlanRevisions.Where(row => row.UserId == owner).ExecuteDeleteAsync();
            await db.MonthlyBudgets.Where(row => row.UserId == owner).ExecuteDeleteAsync();
            await db.OpeningFunds.Where(row => row.UserId == owner).ExecuteDeleteAsync();
            await db.Incomes.Where(row => row.UserId == owner).ExecuteDeleteAsync();
            await db.Users.Where(row => row.Id == owner).ExecuteDeleteAsync();
        }

        async Task<ResponseBatch> Race(params Func<Task<HttpResponseMessage>>[] writes)
        {
            using var gate = contention.Arm(writes.Length);
            return new(await Task.WhenAll(writes.Select(write => write())));
        }
    }

    private static async Task<WebApplication> StartAsync(string connection, TimeProvider clock, string key,
        AccountLockContention contention)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(SpendingPlanController).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        builder.Configuration["Jwt:SigningKey"] = key;
        builder.Configuration["Jwt:Issuer"] = "funded-concurrency";
        builder.Configuration["Jwt:Audience"] = "funded-concurrency-api";
        builder.Services.AddControllers();
        builder.Services.AddInfrastructure(connection);
        builder.Services.ConfigureDbContext<PaceDbContext>(options => options.AddInterceptors(contention));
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

    private static async Task<T> Create<T>(HttpClient client, string route, object body)
    {
        using var response = await client.PostAsJsonAsync(route, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<T> Get<T>(HttpClient client, string route) => (await client.GetFromJsonAsync<T>(route))!;

    private static decimal Money(string amount) => decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);

    private static void AssertBalance(FundingBalance balance, decimal original, decimal spent, decimal reserved)
    {
        Assert.Equal(FinancialAmounts.Format(original), balance.Amount);
        Assert.Equal(FinancialAmounts.Format(spent), balance.Spent);
        Assert.Equal(FinancialAmounts.Format(original - spent), balance.Remaining);
        Assert.Equal(FinancialAmounts.Format(reserved), balance.Reserved);
        Assert.Equal(FinancialAmounts.Format(original - spent - reserved), balance.Unallocated);
    }

    private sealed record ResponseBatch(HttpResponseMessage[] Responses) : IDisposable
    {
        public HttpResponseMessage this[int index] => Responses[index];
        public void Dispose()
        {
            foreach (var response in Responses)
                response.Dispose();
        }
    }

    private sealed class AccountLockContention : DbCommandInterceptor
    {
        private RaceGate? active;

        public RaceGate Arm(int participants)
        {
            var gate = new RaceGate(participants, () => Volatile.Write(ref active, null));
            Volatile.Write(ref active, gate);
            return gate;
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            // Every request must reach the actual MySQL row lock before any request in the race can acquire it.
            if (command.CommandText.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase) &&
                Volatile.Read(ref active) is { } gate)
                await gate.ArriveAsync(cancellationToken);
            return result;
        }
    }

    private sealed class RaceGate(int participants, Action release) : IDisposable
    {
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int remaining = participants;

        public Task ArriveAsync(CancellationToken token)
        {
            if (Interlocked.Decrement(ref remaining) == 0)
                ready.TrySetResult();
            return ready.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
        }

        public void Dispose() => release();
    }
}
