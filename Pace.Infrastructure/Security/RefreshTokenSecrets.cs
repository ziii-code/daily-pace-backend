using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Pace.Application.Accounts;

namespace Pace.Infrastructure.Security;

internal sealed class RefreshTokenSecrets : IRefreshTokenSecrets
{
    public (string Value, byte[] Digest) Generate()
    {
        var value = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        return (value, Digest(value));
    }

    public byte[] Digest(string value) => SHA256.HashData(Encoding.ASCII.GetBytes(value));
}
