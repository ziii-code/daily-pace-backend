using Microsoft.EntityFrameworkCore;

namespace Pace.Infrastructure.Persistence;

public class PaceDbContext : DbContext
{
    public PaceDbContext(
        DbContextOptions<PaceDbContext> options)
        : base(options)
    {
    }
}