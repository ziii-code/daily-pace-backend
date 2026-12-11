using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence.Configurations;

public sealed class PasswordResetChallengeConfiguration : IEntityTypeConfiguration<PasswordResetChallenge>
{
    public void Configure(EntityTypeBuilder<PasswordResetChallenge> builder)
    {
        builder.ToTable("PasswordResetChallenges", table =>
        {
            table.HasCheckConstraint("CK_PasswordReset_Expiry", "`ExpiresAt` > `CreatedAt`");
            table.HasCheckConstraint("CK_PasswordReset_Attempts", "`IncorrectAttempts` BETWEEN 0 AND 5");
            table.HasCheckConstraint("CK_PasswordReset_Grant", """
                ((`GrantDigest` IS NULL) = (`CodeUsedAt` IS NULL)) AND
                ((`GrantExpiresAt` IS NULL) = (`CodeUsedAt` IS NULL)) AND
                (`GrantExpiresAt` IS NULL OR `GrantExpiresAt` > `CodeUsedAt`) AND
                (`GrantUsedAt` IS NULL OR `GrantDigest` IS NOT NULL)
                """);
        });
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.CodeDigest).HasColumnType("binary(32)").IsRequired();
        builder.Property(item => item.GrantDigest).HasColumnType("binary(32)");
        builder.Property(item => item.CreatedAt).HasPrecision(6);
        builder.Property(item => item.ExpiresAt).HasPrecision(6);
        builder.Property(item => item.CodeUsedAt).HasPrecision(6);
        builder.Property(item => item.InvalidatedAt).HasPrecision(6);
        builder.Property(item => item.GrantExpiresAt).HasPrecision(6);
        builder.Property(item => item.GrantUsedAt).HasPrecision(6);
        builder.HasIndex(item => new { item.UserId, item.CreatedAt });
        builder.HasOne<User>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class PasswordResetAttemptConfiguration : IEntityTypeConfiguration<PasswordResetAttempt>
{
    public void Configure(EntityTypeBuilder<PasswordResetAttempt> builder)
    {
        builder.ToTable("PasswordResetAttempts");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.CreatedAt).HasPrecision(6);
        builder.HasIndex(item => new { item.UserId, item.CreatedAt });
        builder.HasOne<User>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
