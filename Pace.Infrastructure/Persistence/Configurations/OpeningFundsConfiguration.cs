using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Infrastructure.Persistence.Configurations;

public sealed class OpeningFundsConfiguration : IEntityTypeConfiguration<OpeningFunds>
{
    public void Configure(EntityTypeBuilder<OpeningFunds> builder)
    {
        builder.ToTable("OpeningFunds", table =>
        {
            var codes = string.Join(", ", RegionalPreferences.SupportedCurrencies.Select(code => $"'{code}'"));
            table.HasCheckConstraint("CK_OpeningFunds_Values",
                $"Amount > 0 AND CHAR_LENGTH(TRIM(Label)) > 0 AND CAST(Currency AS BINARY) IN ({codes})");
        });
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.Currency).HasMaxLength(3);
        builder.Property(row => row.Label).HasMaxLength(100);
        builder.Property(row => row.Amount).HasPrecision(18, 2);
        builder.Property(row => row.SubmissionDigest).HasColumnType("binary(32)");
        builder.Property(row => row.EffectiveOn).HasColumnType("date")
            .HasConversion(value => value.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.HasIndex(row => new { row.UserId, row.ClientSubmissionId }).IsUnique();
        builder.HasIndex(row => new { row.UserId, row.EffectiveOn, row.Id });
        builder.HasAlternateKey(row => new { row.Id, row.UserId, row.Currency });
        builder.HasOne<User>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
