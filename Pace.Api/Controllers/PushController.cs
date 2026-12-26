using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using Pace.Application.Accounts;
using Pace.Domain.Entities;
using Pace.Infrastructure.Persistence;
using Pace.Infrastructure.Push;

namespace Pace.Api.Controllers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubscriptionKeys([Required] string P256dh, [Required] string Auth);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubscribeRequest([Required] string Endpoint, [Required] SubscriptionKeys Keys,
    long? ExpirationTime = null);

[Route("api/push")]
public sealed class PushController(ICurrentUser current, ISessionStore sessions, TimeProvider clock,
    PaceDbContext db, PushSettings settings) : NotificationAccountController(current, sessions, clock)
{
    [HttpGet("public-key")]
    public IActionResult Key() => settings.Enabled ? Ok(new { settings.PublicKey }) : StatusCode(503);

    [HttpPost("subscriptions")]
    public async Task<IActionResult> Subscribe(SubscribeRequest request, CancellationToken token)
    {
        if (!settings.Enabled)
            return StatusCode(503);
        if (!PushEndpoint.Valid(request.Endpoint) || !PushEndpoint.ValidKeys(request.Keys.P256dh, request.Keys.Auth))
            return BadRequest("Invalid push endpoint or encryption keys.");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Endpoint)));
        try
        {
            return await LockedAsync(async (owner, now) =>
            {
                if (request.ExpirationTime is { } millis && (millis <= now.ToUnixTimeMilliseconds() || millis > 253402300799999))
                    return BadRequest("Invalid subscription expiry.");
                var expiry = request.ExpirationTime is { } at ? DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime : (DateTime?)null;
                var device = await db.PushDevices.SingleOrDefaultAsync(d => d.EndpointHash == hash, token);
                if (device is not null)
                {
                    if (device.UserId != owner || device.PublicKey != request.Keys.P256dh || device.Auth != request.Keys.Auth)
                        return Conflict();
                    device.ExpiresAt = expiry;
                    return Ok(new { device.Id });
                }
                device = new PushDevice
                {
                    UserId = owner, Endpoint = request.Endpoint, EndpointHash = hash, PublicKey = request.Keys.P256dh,
                    Auth = request.Keys.Auth, ExpiresAt = expiry
                };
                db.PushDevices.Add(device);
                return StatusCode(201, new { device.Id });
            }, token);
        }
        catch (DbUpdateException ex) when (ex.InnerException is MySqlException { Number: 1062 })
        {
            return Conflict();
        }
    }

    [HttpDelete("subscriptions/{id:guid}")]
    public Task<IActionResult> Unsubscribe(Guid id, CancellationToken token) => LockedAsync(async (owner, _) =>
    {
        await db.PushDevices.Where(d => d.Id == id && d.UserId == owner).ExecuteDeleteAsync(token);
        return NoContent();
    }, token);
}
