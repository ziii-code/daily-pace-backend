using System.Net;
using System.Text.Json;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.Extensions.Configuration;
using Pace.Application.Dashboard;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Push;

public sealed class PushSettings(IConfiguration config)
{
    public string? PublicKey { get; } = config["WebPush:PublicKey"];
    internal string? PrivateKey { get; } = config["WebPush:PrivateKey"];
    internal string? Subject { get; } = config["WebPush:Subject"];
    public bool Enabled => PublicKey?.Length == 87 && PrivateKey?.Length == 43 &&
        Uri.TryCreate(Subject, UriKind.Absolute, out var uri) && uri.Scheme is "mailto" or "https";
}

public enum PushResult { Delivered, Expired, Retry, Rejected }

public interface IPushSender
{
    Task<PushResult> SendAsync(PushDevice device, FinancialNotification item, CancellationToken token);
}

public sealed class WebPushSender(HttpClient http, PushSettings settings) : IPushSender
{
    public async Task<PushResult> SendAsync(PushDevice device, FinancialNotification item, CancellationToken token)
    {
        if (!PushEndpoint.Valid(device.Endpoint) || !PushEndpoint.ValidKeys(device.PublicKey, device.Auth))
            return PushResult.Expired;
        if (!settings.Enabled)
            return PushResult.Retry;

        var sub = new PushSubscription { Endpoint = device.Endpoint };
        sub.SetKey(PushEncryptionKeyName.P256DH, device.PublicKey);
        sub.SetKey(PushEncryptionKeyName.Auth, device.Auth);
        using var vapid = new VapidAuthentication(settings.PublicKey!, settings.PrivateKey!) { Subject = settings.Subject! };
        var client = new PushServiceClient(http) { AutoRetryAfter = false };
        var payload = JsonSerializer.Serialize(new
        {
            id = item.Id, kind = item.Kind, title = "Daily Pace", body = "You have a new notification.",
            deepLink = NotificationLinks.For(item.Id, item.ReminderId, item.SavingsPlanId),
            tag = item.Id.ToString("N")
        });
        var message = new PushMessage(payload) { Topic = item.Id.ToString("N"), TimeToLive = 3600 };
        try
        {
            await client.RequestPushMessageDeliveryAsync(sub, message, vapid, VapidAuthenticationScheme.Vapid, token);
            return PushResult.Delivered;
        }
        catch (PushServiceClientException ex)
        {
            return ex.StatusCode switch
            {
                HttpStatusCode.NotFound or HttpStatusCode.Gone => PushResult.Expired,
                HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => PushResult.Retry,
                _ when (int)ex.StatusCode >= 500 => PushResult.Retry,
                _ => PushResult.Rejected
            };
        }
    }
}
