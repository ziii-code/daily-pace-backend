using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence.Configurations;

public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    internal const string NormalizedEmailIndex = "IX_Users_NormalizedEmail";

    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("Users");
        builder.HasKey(user => user.Id);
        builder.Property(user => user.Id).ValueGeneratedNever();
        builder.Property(user => user.FirstName).IsRequired().HasMaxLength(User.NameMaxLength);
        builder.Property(user => user.LastName).IsRequired().HasMaxLength(User.NameMaxLength);
        builder.Property(user => user.Nickname).HasMaxLength(User.NicknameMaxLength);
        builder.Property(user => user.Email).IsRequired().HasMaxLength(User.EmailMaxLength);
        builder.Property(user => user.NormalizedEmail).IsRequired().HasMaxLength(User.EmailMaxLength)
            .UseCollation("utf8mb4_0900_bin");
        builder.HasIndex(user => user.NormalizedEmail).HasDatabaseName(NormalizedEmailIndex).IsUnique();
        builder.Property(user => user.PasswordHash).IsRequired().HasMaxLength(User.PasswordHashMaxLength);
        builder.Property(user => user.CreatedAt).HasPrecision(6);
        builder.Property(user => user.UpdatedAt).HasPrecision(6);
        builder.HasIndex(user => user.ProfilePictureId).IsUnique();
        builder.Ignore(user => user.DisplayName);
    }
}
