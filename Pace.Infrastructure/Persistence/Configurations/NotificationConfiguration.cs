using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Infrastructure.Persistence.Configurations;

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<PersonalReminder>,
    IEntityTypeConfiguration<PushDevice>, IEntityTypeConfiguration<PushDelivery>
{
    public void Configure(EntityTypeBuilder<PersonalReminder> b)
    {
        b.Property(r => r.Title).HasMaxLength(160);
        b.Property(r => r.Timezone).HasMaxLength(RegionalPreferences.TimezoneMaxLength);
        b.Property(r => r.Recurrence).HasMaxLength(10);
        b.Property(r => r.StartDate).HasColumnType("date").HasConversion(
            date => date.ToDateTime(TimeOnly.MinValue), date => DateOnly.FromDateTime(date));
        b.Property(r => r.Occurrence).HasColumnType("date").HasConversion(
            date => date.ToDateTime(TimeOnly.MinValue), date => DateOnly.FromDateTime(date));
        b.Property(r => r.LocalTime).HasColumnType("time").HasConversion(
            time => time.ToTimeSpan(), time => TimeOnly.FromTimeSpan(time));
        b.HasIndex(r => new { r.UserId, r.CompletedAt, r.Occurrence });
        b.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<PushDevice> b)
    {
        b.Property(d => d.Endpoint).HasMaxLength(2048);
        b.Property(d => d.EndpointHash).HasMaxLength(64);
        b.Property(d => d.PublicKey).HasMaxLength(87);
        b.Property(d => d.Auth).HasMaxLength(22);
        b.HasIndex(d => d.EndpointHash).IsUnique();
        b.HasIndex(d => d.ExpiresAt);
        b.HasOne<User>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<PushDelivery> b)
    {
        b.HasKey(d => new { d.NotificationId, d.DeviceId });
        b.HasIndex(d => d.AvailableAt);
        b.HasOne<FinancialNotification>().WithMany().HasForeignKey(d => d.NotificationId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<PushDevice>().WithMany().HasForeignKey(d => d.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}
