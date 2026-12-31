using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Pace.Infrastructure.Persistence.Configurations;

internal sealed class CredentialCounter
{
    public int Policy { get; set; }
    public int Bucket { get; set; }
    public string Digest { get; set; } = "";
    public int Attempts { get; set; }
    public DateTime? ExpiresAt { get; set; }
}

internal sealed class CredentialCounterConfiguration : IEntityTypeConfiguration<CredentialCounter>
{
    public void Configure(EntityTypeBuilder<CredentialCounter> builder)
    {
        builder.ToTable("CredentialCounters");
        builder.HasKey(x => new { x.Policy, x.Bucket, x.Digest });
        builder.Property(x => x.Digest).HasMaxLength(64);
        builder.HasIndex(x => new { x.Policy, x.ExpiresAt });
        // Permanent per-policy lock rows. Null expiry excludes them from cleanup.
        builder.HasData(new CredentialCounter { Policy = 1 }, new CredentialCounter { Policy = 2 });
    }
}
