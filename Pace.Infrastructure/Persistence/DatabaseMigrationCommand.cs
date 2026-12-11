using Microsoft.EntityFrameworkCore;

namespace Pace.Infrastructure.Persistence;

public static class DatabaseMigrationCommand
{
    public static async Task ApplyAsync(string connectionString, CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<PaceDbContext>().UseMySQL(connectionString).Options;
        await using var database = new PaceDbContext(options);
        await database.Database.MigrateAsync(cancellationToken);
    }
}
