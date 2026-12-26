using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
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
    private bool? enabled;
    public bool Enabled => enabled ??= Validate();

    private bool Validate()
    {
        if (PublicKey?.Length != 87 || PrivateKey?.Length != 43 ||
            !Uri.TryCreate(Subject, UriKind.Absolute, out var uri) || uri.Scheme is not ("mailto" or "https") ||
            string.IsNullOrEmpty(uri.Host))
            return false;

        try
        {
            var point = WebEncoders.Base64UrlDecode(PublicKey);
            var secret = WebEncoders.Base64UrlDecode(PrivateKey);
            if (point.Length != 65 || point[0] != 4 || secret.Length != 32 ||
                WebEncoders.Base64UrlEncode(point) != PublicKey || WebEncoders.Base64UrlEncode(secret) != PrivateKey)
                return false;

            using var verifier = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = point[1..33], Y = point[33..] }
            });
            using var signer = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = secret });
            var challenge = RandomNumberGenerator.GetBytes(32);
            return verifier.VerifyHash(challenge, signer.SignHash(challenge));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            return false;
        }
    }
}

public enum PushResult { Delivered, Expired, Retry, Rejected }

public readonly record struct PushResponse(PushResult Result, RetryConditionHeaderValue? RetryAfter = null);

public interface IPushSender
{
    Task<PushResponse> SendAsync(PushDevice device, FinancialNotification item, CancellationToken token);
}

public sealed class WebPushSender(HttpClient http, PushSettings settings) : IPushSender
{
    public async Task<PushResponse> SendAsync(PushDevice device, FinancialNotification item, CancellationToken token)
    {
        if (!PushEndpoint.Valid(device.Endpoint) || !PushEndpoint.ValidKeys(device.PublicKey, device.Auth))
            return new(PushResult.Expired);
        if (!settings.Enabled)
            return new(PushResult.Retry);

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
            return new(PushResult.Delivered);
        }
        catch (PushServiceClientException ex)
        {
            var result = ex.StatusCode switch
            {
                HttpStatusCode.NotFound or HttpStatusCode.Gone => PushResult.Expired,
                HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => PushResult.Retry,
                _ when (int)ex.StatusCode >= 500 => PushResult.Retry,
                _ => PushResult.Rejected
            };
            return new(result, ex.Headers?.RetryAfter);
        }
    }
}
