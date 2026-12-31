using Microsoft.EntityFrameworkCore;
using Pace.Application.Accounts;

namespace Pace.Infrastructure.Email.Outbox;

internal enum WorkState { Pending, Leased, Sending, Accepted, Suppressed, Failed, Ambiguous }

internal abstract class EmailWork
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public EmailPurpose Purpose { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime AvailableAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public WorkState Status { get; set; }
    public int Attempts { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }
    public string? LastFailureCode { get; set; }
    public string? KeyId { get; set; }
    public byte[]? Nonce { get; set; }
    public byte[]? Tag { get; set; }
    public byte[]? Ciphertext { get; set; }

    public void Finish(WorkState state, DateTime now, string? reason = null)
    {
        Status = state;
        CompletedAt = now;
        LastFailureCode = reason;
        LeaseId = null;
        LeaseExpiresAt = null;
        KeyId = null;
        Ciphertext = Nonce = Tag = null;
    }
}

internal sealed class EmailRequest : EmailWork;

internal sealed class OutgoingEmail : EmailWork
{
    public Guid UserId { get; set; }
    public Guid? ChallengeId { get; set; }
    public Guid DeduplicationKey { get; set; }
    public string? ProviderMessageId { get; set; }
}

internal sealed class EmailCapacity
{
    public int Id { get; set; }
    public int Active { get; set; }
    public DateTime? PausedUntil { get; set; }
    public const int Deliveries = 3;

    public static void Configure(ModelBuilder model)
    {
        var counters = model.Entity<EmailCapacity>();
        counters.ToTable("EmailCapacityCounters");
        counters.Property(x => x.Id).ValueGeneratedNever();
        counters.HasData(new EmailCapacity { Id = 1 }, new EmailCapacity { Id = 2 }, new EmailCapacity { Id = Deliveries });
        ConfigureQueue<EmailRequest>("EmailDeliveryRequests");
        ConfigureQueue<OutgoingEmail>("EmailOutbox");
        var mail = model.Entity<OutgoingEmail>();
        mail.HasIndex(x => x.DeduplicationKey).IsUnique();
        mail.HasIndex(x => new { x.UserId, x.ChallengeId });
        mail.Property(x => x.ProviderMessageId).HasMaxLength(255);

        void ConfigureQueue<T>(string table) where T : EmailWork
        {
            var rows = model.Entity<T>();
            rows.ToTable(table);
            rows.Property(x => x.Id).ValueGeneratedNever();
            rows.Property(x => x.KeyId).HasMaxLength(32);
            rows.Property(x => x.LastFailureCode).HasMaxLength(40);
            rows.Property(x => x.Nonce).HasColumnType("binary(12)");
            rows.Property(x => x.Tag).HasColumnType("binary(16)");
            rows.Property(x => x.Ciphertext).HasColumnType("blob");
            rows.HasIndex(x => new { x.CompletedAt, x.AvailableAt, x.Id });
            rows.HasIndex(x => new { x.Status, x.LeaseExpiresAt });
            rows.HasIndex(x => new { x.KeyId, x.Nonce }).IsUnique();
        }
    }
}
