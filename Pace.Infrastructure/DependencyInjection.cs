using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pace.Infrastructure.Persistence;

namespace Pace.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "MySQL requires the ConnectionStrings:DefaultConnection configuration setting.");
        }

        return services.AddDbContext<PaceDbContext>(options => options.UseMySQL(connectionString));
    }
}
