using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pace.Application.Accounts;
using Pace.Application.Calendar;
using Pace.Domain.Entities;

namespace Pace.Application.Expenses;

public sealed class ExpenseService(ICurrentUser current, ISessionStore sessions, IExpenseStore expenses,
    UserCalendar calendar, TimeProvider clock)
{
    public async Task<ExpensePage?> ListAsync(ExpenseQuery query, CancellationToken token)
    {
        if (current.UserId is not { } owner || current.SessionId is null)
            return null;

        return await expenses.ListAsync(owner, query, token);
    }

    public async Task<ExpenseResult> GetAsync(Guid id, CancellationToken token)
    {
        if (current.UserId is not { } owner || current.SessionId is null)
            return new(ExpenseStatus.Unauthorized);

        var expense = await expenses.FindAsync(owner, id, token);
        if (expense is null)
            return new(ExpenseStatus.Missing);

        var category = await expenses.FindCategoryAsync(owner, expense.CategoryId, token);
        return category is null ? new(ExpenseStatus.Missing) : Success(expense, category);
    }

    public async Task<ExpenseResult> CreateAsync(CreateExpenseRequest request, CancellationToken token)
    {
        var details = new ExpenseDetails(request.CategoryId, request.Amount, request.ExpenseDate,
            request.PaymentMethod, Clean(request.Description), Clean(request.Notes), request.IncomeSourceId);
        // Explicit canonical representation stays stable across edits and process restarts.
        var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new string?[]
        {
            request.Currency, details.CategoryId.ToString("D"), details.Amount.ToString("F2", CultureInfo.InvariantCulture),
            details.ExpenseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), details.PaymentMethod,
            details.Description, details.Notes
        }.Concat(details.IncomeSourceId is { } source ? [source.ToString("D")] : Array.Empty<string>()).ToArray()));

        try
        {
            return await WriteAsync(async (owner, now) =>
            {
                var prior = await expenses.FindSubmissionAsync(owner, request.ClientSubmissionId, token);
                if (prior is not null)
                    return await ReplayAsync(owner, prior, digest, token);

                var category = await expenses.FindCategoryAsync(owner, details.CategoryId, token);
                if (category is null || category.IsArchived)
                    return new(ExpenseStatus.InvalidCategory);
                if (await IsFutureAsync(owner, details.ExpenseDate, now, token))
                    return new(ExpenseStatus.FutureDate);
                if (details.IncomeSourceId is { } sourceId &&
                    !await expenses.IsValidIncomeSourceAsync(owner, sourceId, request.Currency, details.ExpenseDate, token))
                    return new(ExpenseStatus.InvalidIncomeSource);

                var expense = new Expense(owner, request.ClientSubmissionId, digest, request.Currency, details, now.UtcDateTime);
                expenses.Add(expense);
                await expenses.SaveAsync(token);
                return new(ExpenseStatus.Created, ExpenseResponse.From(expense, category));
            }, token);
        }
        catch (ExpenseSubmissionConflictException)
        {
            return await WriteAsync(async (owner, _) =>
            {
                var prior = await expenses.FindSubmissionAsync(owner, request.ClientSubmissionId, token);
                return prior is null ? new(ExpenseStatus.Conflict) : await ReplayAsync(owner, prior, digest, token);
            }, token);
        }
    }

    public Task<ExpenseResult> UpdateAsync(Guid id, UpdateExpenseRequest request, CancellationToken token) =>
        WriteAsync(async (owner, now) =>
        {
            var expense = await expenses.FindAsync(owner, id, token);
            if (expense is null)
                return new(ExpenseStatus.Missing);

            var category = await expenses.FindCategoryAsync(owner, request.CategoryId, token);
            if (category is null || (category.IsArchived && category.Id != expense.CategoryId))
                return new(ExpenseStatus.InvalidCategory);
            if (request.ExpenseDate != expense.ExpenseDate && await IsFutureAsync(owner, request.ExpenseDate, now, token))
                return new(ExpenseStatus.FutureDate);

            var sourceId = request.HasIncomeSourceId ? request.IncomeSourceId : expense.IncomeSourceId;
            if (sourceId is { } selected &&
                !await expenses.IsValidIncomeSourceAsync(owner, selected, expense.Currency, request.ExpenseDate, token))
                return new(ExpenseStatus.InvalidIncomeSource);

            expense.Update(new(request.CategoryId, request.Amount, request.ExpenseDate, request.PaymentMethod,
                Clean(request.Description), Clean(request.Notes), sourceId), now.UtcDateTime);
            await expenses.SaveAsync(token);
            return Success(expense, category);
        }, token);

    public Task<ExpenseResult> DeleteAsync(Guid id, CancellationToken token) => WriteAsync(async (owner, now) =>
    {
        var expense = await expenses.FindAsync(owner, id, token);
        if (expense is null)
            return new(ExpenseStatus.Missing);

        expense.Delete(now.UtcDateTime);
        return new(ExpenseStatus.Success);
    }, token);

    private async Task<ExpenseResult> ReplayAsync(Guid owner, Expense prior, byte[] digest, CancellationToken token)
    {
        if (prior.DeletedAt.HasValue || !CryptographicOperations.FixedTimeEquals(prior.SubmissionDigest, digest))
            return new(ExpenseStatus.Conflict);

        var category = await expenses.FindCategoryAsync(owner, prior.CategoryId, token);
        return category is null ? new(ExpenseStatus.Conflict) : Success(prior, category);
    }

    private async Task<bool> IsFutureAsync(Guid owner, DateOnly date, DateTimeOffset now, CancellationToken token) =>
        date > calendar.LocalDateAt(now, await expenses.GetTimezoneAsync(owner, token));

    private async Task<ExpenseResult> WriteAsync(Func<Guid, DateTimeOffset, Task<ExpenseResult>> write, CancellationToken token)
    {
        if (current.UserId is not { } owner || current.SessionId is not { } session)
            return new(ExpenseStatus.Unauthorized);

        return await sessions.WithAccountLockAsync<ExpenseResult>(owner, async _ =>
        {
            var instant = clock.GetUtcNow();
            var now = instant.AddTicks(-(instant.Ticks % TimeSpan.TicksPerMicrosecond));
            return await sessions.FindEligibleProfileAsync(owner, session, now.UtcDateTime, token) is null
                ? new(ExpenseStatus.Unauthorized) : await write(owner, now);
        }, token) ?? new(ExpenseStatus.Unauthorized);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ExpenseResult Success(Expense expense, ExpenseCategoryResponse category) =>
        new(ExpenseStatus.Success, ExpenseResponse.From(expense, category));
}
