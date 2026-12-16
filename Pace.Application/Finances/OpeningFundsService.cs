using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pace.Application.Accounts;
using Pace.Application.Budgets;
using Pace.Application.Calendar;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Application.Finances;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateOpeningFunds(Guid ClientSubmissionId, string Label, string Currency,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] decimal Amount, DateOnly EffectiveOn);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateOpeningFunds(string Label,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] decimal Amount, DateOnly EffectiveOn);

public sealed class OpeningFundsService(IFundingStore funding, ISpendingPlanStore plans, ISessionStore sessions,
    ICurrentUser current, UserCalendar calendar, TimeProvider clock)
{
    public Task<PlanResult<FundingBalance>> GetAsync(FundingSource source, CancellationToken token) =>
        ReadAsync(async (owner, today) => await funding.PositionAsync(owner, source, today, token) is { } row
            ? new PlanResult<FundingBalance>(PlanStatus.Ok, row.Describe()) : new(PlanStatus.Missing), token);

    public Task<PlanResult<FinancialPage<FundingBalance>>> ListAsync(int page, int size, CancellationToken token) =>
        ReadAsync(async (owner, today) =>
        {
            var rows = await funding.OpeningIdsAsync(owner, page, size, token);
            var result = new List<FundingBalance>(rows.Items.Count);
            foreach (var id in rows.Items)
                if (await funding.PositionAsync(owner, new("openingFunds", id), today, token) is { } position)
                    result.Add(position.Describe());
            return new PlanResult<FinancialPage<FundingBalance>>(PlanStatus.Ok, new(result, page, size, rows.TotalCount));
        }, token);

    public Task<PlanResult<FundingBalance>> CreateAsync(CreateOpeningFunds request, CancellationToken token) =>
        WriteAsync(async (owner, today, now) =>
        {
            var label = request.Label?.Trim();
            if (request.ClientSubmissionId == Guid.Empty || !RegionalPreferences.IsSupportedCurrency(request.Currency) ||
                !Valid(label, request.Amount, request.EffectiveOn, today))
                return new(PlanStatus.InvalidSettings);

            var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                Label = label, request.Currency, Amount = FinancialAmounts.Format(request.Amount), request.EffectiveOn
            }));
            var item = await funding.SubmissionAsync(owner, request.ClientSubmissionId, token);
            if (item is not null)
                return item.ArchivedAt.HasValue || !CryptographicOperations.FixedTimeEquals(item.SubmissionDigest, digest)
                    ? new(PlanStatus.Conflict) : await ResultAsync(item, today, PlanStatus.Ok, token);

            item = new(owner, request.ClientSubmissionId, digest, request.Currency, label!, request.Amount, request.EffectiveOn, now);
            funding.Add(item);
            await plans.SaveAsync(token);
            return await ResultAsync(item, today, PlanStatus.Created, token);
        }, token);

    public Task<PlanResult<FundingBalance>> UpdateAsync(Guid id, UpdateOpeningFunds request, CancellationToken token) =>
        WriteAsync(async (owner, today, now) =>
        {
            var item = await funding.OpeningAsync(owner, id, token);
            if (item is null)
                return new(PlanStatus.Missing);
            if (item.ArchivedAt.HasValue)
                return new(PlanStatus.Conflict);

            var label = request.Label?.Trim();
            if (!Valid(label, request.Amount, request.EffectiveOn, today))
                return new(PlanStatus.InvalidSettings);
            var source = new FundingSource("openingFunds", id);
            if (request.EffectiveOn != item.EffectiveOn && await funding.HasDependenciesAsync(owner, source, token))
                return new(PlanStatus.Conflict);
            var position = await funding.PositionAsync(owner, source, today, token);
            if (position is { Reserved: > 0 } && request.Amount < item.Amount &&
                request.Amount < position.Spent + position.Reserved)
                return new(PlanStatus.Conflict);
            item.Update(label!, request.Amount, request.EffectiveOn, now);
            await plans.SaveAsync(token);
            return await ResultAsync(item, today, PlanStatus.Ok, token);
        }, token);

    public Task<PlanResult<FundingBalance>> ArchiveAsync(Guid id, CancellationToken token) =>
        WriteAsync(async (owner, today, now) =>
        {
            var item = await funding.OpeningAsync(owner, id, token);
            if (item is null)
                return new(PlanStatus.Missing);
            if (!item.ArchivedAt.HasValue && await funding.HasDependenciesAsync(owner, new("openingFunds", id), token))
                return new(PlanStatus.Conflict);
            item.Archive(now);
            return new(PlanStatus.Ok);
        }, token);

    private async Task<PlanResult<FundingBalance>> ResultAsync(OpeningFunds row, DateOnly today, PlanStatus status,
        CancellationToken token) => new(status, (await funding.PositionAsync(row.UserId, new("openingFunds", row.Id), today, token))!.Describe());

    private static bool Valid(string? label, decimal amount, DateOnly date, DateOnly today) =>
        label is { Length: > 0 and <= 100 } && TransactionRules.IsValidAmount(amount) &&
        date >= TransactionRules.EarliestDate && date <= today;

    private async Task<PlanResult<T>> ReadAsync<T>(Func<Guid, DateOnly, Task<PlanResult<T>>> operation,
        CancellationToken token) where T : class
    {
        if (current.UserId is not { } owner || current.SessionId is not { } session)
            return new(PlanStatus.Unauthorized);
        return await plans.InSnapshotAsync(async () =>
        {
            var now = clock.GetUtcNow();
            if (await sessions.FindEligibleProfileAsync(owner, session, now.UtcDateTime, token) is null)
                return new(PlanStatus.Unauthorized);
            var (_, timezone) = await plans.PreferencesAsync(owner, token);
            return await operation(owner, calendar.LocalDateAt(now, timezone));
        }, token);
    }

    private async Task<PlanResult<FundingBalance>> WriteAsync(
        Func<Guid, DateOnly, DateTime, Task<PlanResult<FundingBalance>>> operation, CancellationToken token)
    {
        if (current.UserId is not { } owner || current.SessionId is not { } session)
            return new(PlanStatus.Unauthorized);
        return await sessions.WithAccountLockAsync<PlanResult<FundingBalance>>(owner, async _ =>
        {
            var now = clock.GetUtcNow();
            if (await sessions.FindEligibleProfileAsync(owner, session, now.UtcDateTime, token) is null)
                return new(PlanStatus.Unauthorized);
            var (_, timezone) = await plans.PreferencesAsync(owner, token);
            return await operation(owner, calendar.LocalDateAt(now, timezone), now.UtcDateTime);
        }, token) ?? new(PlanStatus.Unauthorized);
    }
}
