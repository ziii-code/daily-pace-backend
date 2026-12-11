using Microsoft.EntityFrameworkCore;
using Pace.Application.Accounts;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

internal sealed class UserPreferencesStore(PaceDbContext context) : IUserPreferencesStore
{
    public Task<UserPreferences> FindForUpdateAsync(Guid userId, CancellationToken cancellationToken) =>
        context.UserPreferences.SingleAsync(settings => settings.UserId == userId, cancellationToken);
}
