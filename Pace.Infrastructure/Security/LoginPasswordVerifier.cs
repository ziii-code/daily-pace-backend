using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Pace.Application.Accounts;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Security;

internal sealed class LoginPasswordVerifier(IPasswordHasher<string> hasher) : ILoginPasswordVerifier
{
    private readonly string dummyHash = hasher.HashPassword("", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

    public bool Verify(User? user, string password, out string? upgradedHash)
    {
        upgradedHash = null;
        if (user is null)
        {
            hasher.VerifyHashedPassword("", dummyHash, password);
            return false;
        }

        PasswordVerificationResult result;
        try
        {
            result = hasher.VerifyHashedPassword(user.Email, user.PasswordHash, password);
        }
        catch (FormatException)
        {
            hasher.VerifyHashedPassword("", dummyHash, password);
            return false;
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded && user.IsActive && user.IsEmailVerified)
        {
            upgradedHash = hasher.HashPassword(user.Email, password);
        }
        return result != PasswordVerificationResult.Failed;
    }
}
