using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence.Configurations;

public sealed class NoSpendDayConfiguration : IEntityTypeConfiguration<NoSpendDay>
{
    public void Configure(EntityTypeBuilder<NoSpendDay> builder)
    {
        builder.HasKey(row => new { row.UserId, row.Date });
        builder.Property(row => row.Date).HasColumnType("date")
            .HasConversion(value => value.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.Property(row => row.ConfirmedAt).HasPrecision(6);
        builder.HasOne<User>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class FinancialNotificationConfiguration : IEntityTypeConfiguration<FinancialNotification>
{
    public void Configure(EntityTypeBuilder<FinancialNotification> builder)
    {
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.Kind).HasMaxLength(32).IsRequired();
        builder.Property(row => row.EventKey).HasMaxLength(48).IsRequired();
        builder.Property(row => row.Currency).HasMaxLength(3);
        builder.Property(row => row.PeriodDate).HasColumnType("date")
            .HasConversion(value => value.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.Property(row => row.CreatedAt).HasPrecision(6);
        builder.Property(row => row.Summary).HasColumnType("longtext").HasConversion(
            value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
            json => JsonSerializer.Deserialize<NotificationSummary>(json, (JsonSerializerOptions?)null));
        builder.Property(row => row.ReadAt).HasPrecision(6);
        builder.HasIndex(row => new { row.UserId, row.EventKey }).IsUnique();
        builder.HasIndex(row => new { row.UserId, row.CreatedAt, row.Id });
        builder.HasIndex(row => new { row.UserId, row.ReadAt, row.CreatedAt, row.Id });
        builder.HasOne<User>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
