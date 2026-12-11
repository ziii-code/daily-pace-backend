using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using Pace.Application.Accounts;
using Pace.Domain.Entities;
using Pace.Infrastructure.Persistence.Configurations;

namespace Pace.Infrastructure.Persistence;

internal sealed class UserRegistrationStore(PaceDbContext context) : IUserRegistrationStore
{
    public async Task<bool> TryAddAsync(User user, CancellationToken cancellationToken)
    {
        var preferences = new UserPreferences(user.Id, user.CreatedAt);
        context.Users.Add(user);
        context.UserPreferences.Add(preferences);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is MySqlException { Number: 1062 } duplicate &&
            (duplicate.Message.EndsWith($"'{UserConfiguration.NormalizedEmailIndex}'", StringComparison.OrdinalIgnoreCase) ||
             duplicate.Message.EndsWith($".{UserConfiguration.NormalizedEmailIndex}'", StringComparison.OrdinalIgnoreCase)))
        {
            context.Entry(preferences).State = EntityState.Detached;
            context.Entry(user).State = EntityState.Detached;
            return false;
        }
    }
}
