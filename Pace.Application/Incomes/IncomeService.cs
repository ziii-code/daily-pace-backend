using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pace.Application.Accounts;
using Pace.Application.Calendar;
using Pace.Application.Dashboard;
using Pace.Domain.Entities;

namespace Pace.Application.Incomes;

public sealed class IncomeService(ICurrentUser current, ISessionStore sessions, IIncomeStore incomes,
    UserCalendar calendar, TimeProvider clock, Pace.Application.Finances.IFundingStore funding,
    IFinancialNotificationEvaluator notifications)
{
    public async Task<IncomePage?> ListAsync(IncomeQuery query, CancellationToken token)
    {
        if (current.UserId is not { } owner || current.SessionId is null)
            return null;

        return await incomes.ListAsync(owner, query, token);
    }

    public async Task<IncomeResult> GetAsync(Guid id, CancellationToken token)
    {
        if (current.UserId is not { } owner || current.SessionId is null)
            return new(IncomeStatus.Unauthorized);

        var income = await incomes.FindAsync(owner, id, token);
        if (income is null)
            return new(IncomeStatus.Missing);

        var category = await incomes.FindCategoryAsync(owner, income.CategoryId, token);
        return category is null ? new(IncomeStatus.Missing) : Success(income, category);
    }

    public async Task<IncomeResult> CreateAsync(CreateIncomeRequest request, CancellationToken token)
    {
        var details = new IncomeDetails(request.CategoryId, request.Amount, request.IncomeDate,
            request.PaymentMethod, Clean(request.Description), Clean(request.Notes), Clean(request.SourceName));
        // Explicit canonical representation stays stable across edits and process restarts.
        var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new string?[]
        {
            request.Currency, details.CategoryId.ToString("D"), details.Amount.ToString("F2", CultureInfo.InvariantCulture),
            details.IncomeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), details.PaymentMethod,
            details.Description, details.Notes
        }.Concat(details.SourceName is { } source ? [source] : Array.Empty<string>()).ToArray()));

        try
        {
            return await WriteAsync(async (owner, now) =>
            {
                var prior = await incomes.FindSubmissionAsync(owner, request.ClientSubmissionId, token);
                if (prior is not null)
                    return await ReplayAsync(owner, prior, digest, token);

                var category = await incomes.FindCategoryAsync(owner, details.CategoryId, token);
                if (category is null || category.IsArchived)
                    return new(IncomeStatus.InvalidCategory);
                if (await IsFutureAsync(owner, details.IncomeDate, now, token))
                    return new(IncomeStatus.FutureDate);

                var income = new Income(owner, request.ClientSubmissionId, digest, request.Currency, details, now.UtcDateTime);
                incomes.Add(income);
                await incomes.SaveAsync(token);
                return new(IncomeStatus.Created, IncomeResponse.From(income, category));
            }, token);
        }
        catch (IncomeSubmissionConflictException)
        {
            return await WriteAsync(async (owner, _) =>
            {
                var prior = await incomes.FindSubmissionAsync(owner, request.ClientSubmissionId, token);
                return prior is null ? new(IncomeStatus.Conflict) : await ReplayAsync(owner, prior, digest, token);
            }, token);
        }
    }

    public Task<IncomeResult> UpdateAsync(Guid id, UpdateIncomeRequest request, CancellationToken token) =>
        WriteAsync(async (owner, now) =>
        {
            var income = await incomes.FindAsync(owner, id, token);
            if (income is null)
                return new(IncomeStatus.Missing);

            var category = await incomes.FindCategoryAsync(owner, request.CategoryId, token);
            if (category is null || (category.IsArchived && category.Id != income.CategoryId))
                return new(IncomeStatus.InvalidCategory);
            if (request.IncomeDate != income.IncomeDate && await IsFutureAsync(owner, request.IncomeDate, now, token))
                return new(IncomeStatus.FutureDate);

            if (request.IncomeDate != income.IncomeDate &&
                (await incomes.HasActiveAllocationsAsync(owner, id, request.IncomeDate, token) ||
                 await funding.HasBudgetDependenciesAsync(owner, new("income", id), token)))
                return new(IncomeStatus.ActiveAllocations);

            if (request.Amount < income.Amount)
            {
                var today = calendar.LocalDateAt(now, await incomes.GetTimezoneAsync(owner, token));
                var position = await funding.PositionAsync(owner, new("income", id), today, token);
                if (position is { Reserved: > 0 } && request.Amount < position.Spent + position.Reserved)
                    return new(IncomeStatus.ActiveAllocations);
            }

            income.Update(new(request.CategoryId, request.Amount, request.IncomeDate, request.PaymentMethod,
                Clean(request.Description), Clean(request.Notes),
                request.HasSourceName ? Clean(request.SourceName) : income.SourceName), now.UtcDateTime);
            await incomes.SaveAsync(token);
            return Success(income, category);
        }, token);

    public Task<IncomeResult> DeleteAsync(Guid id, CancellationToken token) => WriteAsync(async (owner, now) =>
    {
        var income = await incomes.FindAsync(owner, id, token);
        if (income is null)
            return new(IncomeStatus.Missing);

        if (await funding.HasDependenciesAsync(owner, new("income", id), token))
            return new(IncomeStatus.ActiveAllocations);

        income.Delete(now.UtcDateTime);
        return new(IncomeStatus.Success);
    }, token);

    private async Task<IncomeResult> ReplayAsync(Guid owner, Income prior, byte[] digest, CancellationToken token)
    {
        if (prior.DeletedAt.HasValue || !CryptographicOperations.FixedTimeEquals(prior.SubmissionDigest, digest))
            return new(IncomeStatus.Conflict);

        var category = await incomes.FindCategoryAsync(owner, prior.CategoryId, token);
        return category is null ? new(IncomeStatus.Conflict) : Success(prior, category);
    }

    private async Task<bool> IsFutureAsync(Guid owner, DateOnly date, DateTimeOffset now, CancellationToken token) =>
        date > calendar.LocalDateAt(now, await incomes.GetTimezoneAsync(owner, token));

    private async Task<IncomeResult> WriteAsync(Func<Guid, DateTimeOffset, Task<IncomeResult>> write, CancellationToken token)
    {
        if (current.UserId is not { } owner || current.SessionId is not { } session)
            return new(IncomeStatus.Unauthorized);

        return await sessions.WithAccountLockAsync<IncomeResult>(owner, async _ =>
        {
            var instant = clock.GetUtcNow();
            var now = instant.AddTicks(-(instant.Ticks % TimeSpan.TicksPerMicrosecond));
            if (await sessions.FindEligibleProfileAsync(owner, session, now.UtcDateTime, token) is null)
                return new(IncomeStatus.Unauthorized);

            var result = await write(owner, now);
            if (result.Status is IncomeStatus.Success or IncomeStatus.Created)
                await notifications.EvaluateAsync(owner, now, token);
            return result;
        }, token) ?? new(IncomeStatus.Unauthorized);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IncomeResult Success(Income income, IncomeCategoryResponse category) =>
        new(IncomeStatus.Success, IncomeResponse.From(income, category));
}
