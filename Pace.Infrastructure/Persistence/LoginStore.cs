using Microsoft.EntityFrameworkCore;
using Pace.Application.Accounts;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

internal sealed class LoginStore(PaceDbContext context) : ILoginStore
{
    public Task<User?> FindAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        context.Users.AsNoTracking().SingleOrDefaultAsync(user => user.NormalizedEmail == normalizedEmail, cancellationToken);

}
