using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace Pace.Infrastructure.Push;

public static partial class PushEndpoint
{
    // Accept canonical browser push URLs only. No ports, credentials, queries, escapes or redirects.
    [GeneratedRegex(@"\Ahttps://(?:fcm\.googleapis\.com/(?:fcm/send|wp)|updates\.push\.services\.mozilla\.com/wpush/v[12]|web\.push\.apple\.com)/[A-Za-z0-9_:=.-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProviderUrl();

    public static bool Valid(string? endpoint) => endpoint is { Length: <= 2048 } && ProviderUrl().IsMatch(endpoint) &&
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.AbsoluteUri == endpoint;

    public static bool ValidKeys(string? key, string? auth)
    {
        if (key?.Length != 87 || auth?.Length != 22)
            return false;
        try
        {
            var raw = WebEncoders.Base64UrlDecode(key);
            var secret = WebEncoders.Base64UrlDecode(auth);
            if (raw.Length != 65 || raw[0] != 4 || secret.Length != 16 ||
                WebEncoders.Base64UrlEncode(raw) != key || WebEncoders.Base64UrlEncode(secret) != auth)
                return false;
            using var point = ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = raw[1..33], Y = raw[33..] }
            });
            return true;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    public static bool PublicAddress(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork)
            return false;
        var b = ip.GetAddressBytes();
        return b[0] is not (0 or 10 or 127 or >= 224) &&
            !(b[0] == 100 && b[1] is >= 64 and <= 127) &&
            !(b[0] == 169 && b[1] == 254) && !(b[0] == 172 && b[1] is >= 16 and <= 31) &&
            !(b[0] == 192 && b[1] is 0 or 88 or 168) &&
            !(b[0] == 198 && b[1] is 18 or 19 or 51) && !(b[0] == 203 && b[1] == 0);
    }

    public static SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
        ConnectCallback = async (context, token) =>
        {
            var endpoint = context.DnsEndPoint;
            if (endpoint.Port != 443 || !Valid(context.InitialRequestMessage.RequestUri?.AbsoluteUri) ||
                context.InitialRequestMessage.RequestUri!.Host != endpoint.Host)
                throw new HttpRequestException("Unsupported push service.");

            // Resolve once, then connect directly to a vetted address, retaining normal TLS host validation.
            var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, AddressFamily.InterNetwork, token);
            var permitted = addresses.Where(PublicAddress).ToArray();
            if (permitted.Length == 0)
                throw new HttpRequestException("No public push address.");
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(permitted, 443, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    };
}
