using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence.Configurations;

public sealed class EmailVerificationCodeConfiguration : IEntityTypeConfiguration<EmailVerificationCode>
{
    public void Configure(EntityTypeBuilder<EmailVerificationCode> builder)
    {
        builder.ToTable("EmailVerificationCodes", table =>
        {
            table.HasCheckConstraint("CK_Verification_Attempts", "`AttemptCount` BETWEEN 0 AND 5");
            table.HasCheckConstraint("CK_Verification_Expiry", "`ExpiresAt` > `CreatedAt`");
            table.HasCheckConstraint("CK_Verification_State", "`UsedAt` IS NULL OR `InvalidatedAt` IS NULL");
        });
        builder.HasKey(challenge => challenge.Id);
        builder.Property(challenge => challenge.Id).ValueGeneratedNever();
        builder.Property(challenge => challenge.CodeHash).HasColumnType("binary(32)").IsRequired();
        builder.Property(challenge => challenge.CreatedAt).HasPrecision(6);
        builder.Property(challenge => challenge.ExpiresAt).HasPrecision(6);
        builder.Property(challenge => challenge.UsedAt).HasPrecision(6);
        builder.Property(challenge => challenge.InvalidatedAt).HasPrecision(6);
        builder.HasIndex(challenge => new { challenge.UserId, challenge.CreatedAt });
        builder.HasOne<User>().WithMany().HasForeignKey(challenge => challenge.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
