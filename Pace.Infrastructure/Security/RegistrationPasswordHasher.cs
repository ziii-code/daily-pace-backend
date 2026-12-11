using Microsoft.AspNetCore.Identity;
using Pace.Application.Accounts;

namespace Pace.Infrastructure.Security;

internal sealed class RegistrationPasswordHasher(IPasswordHasher<string> passwordHasher) : IRegistrationPasswordHasher
{
    public string Hash(string email, string password) => passwordHasher.HashPassword(email, password);
}
