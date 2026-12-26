namespace Pace.Domain.Entities;

public sealed class PushDevice
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid UserId { get; init; }
    public required string Endpoint { get; init; }
    public required string EndpointHash { get; init; }
    public required string PublicKey { get; init; }
    public required string Auth { get; init; }
    public DateTime? ExpiresAt { get; set; }
}

public sealed class PushDelivery
{
    public Guid NotificationId { get; init; }
    public Guid DeviceId { get; init; }
    public DateTime AvailableAt { get; set; }
    public int Attempts { get; set; }
    public Guid? Lease { get; set; }
}
