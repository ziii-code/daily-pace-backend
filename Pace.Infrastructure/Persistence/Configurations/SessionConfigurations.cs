using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence.Configurations;

public sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> builder)
    {
        builder.ToTable("UserSessions", table =>
        {
            table.HasCheckConstraint("CK_UserSessions_Expiry", "`ExpiresAt` > `CreatedAt`");
            table.HasCheckConstraint("CK_UserSessions_Revocation", "(`RevokedAt` IS NULL) = (`RevocationReason` IS NULL)");
        });
        builder.HasKey(session => session.Id);
        builder.Property(session => session.Id).ValueGeneratedNever();
        builder.Property(session => session.CreatedAt).HasPrecision(6);
        builder.Property(session => session.ExpiresAt).HasPrecision(6);
        builder.Property(session => session.LastActivityAt).HasPrecision(6);
        builder.Property(session => session.RevokedAt).HasPrecision(6);
        builder.Property(session => session.RevocationReason).HasMaxLength(32);
        builder.HasIndex(session => session.ExpiresAt);
        builder.Property(session => session.BrowserCredentialHash).HasColumnType("binary(32)");
        builder.HasIndex(session => session.BrowserCredentialHash).IsUnique();
        builder.HasOne<User>().WithMany().HasForeignKey(session => session.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.ToTable("RefreshTokens", table =>
        {
            table.HasCheckConstraint("CK_RefreshTokens_Expiry", "`ExpiresAt` > `CreatedAt`");
            table.HasCheckConstraint("CK_RefreshTokens_Rotation", "(`ConsumedAt` IS NULL) = (`ReplacedByTokenId` IS NULL)");
        });
        builder.HasKey(token => token.Id);
        builder.Property(token => token.Id).ValueGeneratedNever();
        builder.Property(token => token.TokenHash).HasColumnType("binary(32)").IsRequired();
        builder.Property(token => token.CreatedAt).HasPrecision(6);
        builder.Property(token => token.ExpiresAt).HasPrecision(6);
        builder.Property(token => token.ConsumedAt).HasPrecision(6);
        builder.Property(token => token.RevokedAt).HasPrecision(6);
        builder.HasIndex(token => token.TokenHash).IsUnique();
        builder.HasIndex(token => token.ReplacedByTokenId).IsUnique();
        builder.HasOne<UserSession>().WithMany().HasForeignKey(token => token.SessionId).OnDelete(DeleteBehavior.Cascade);
    }
}
