using Microsoft.AspNetCore.Identity;
using UniversalPOS.Application.Abstractions.Security;

namespace UniversalPOS.Infrastructure.Security;

/// <summary>
/// PBKDF2 (HMAC-SHA512, 100,000 iterations, random salt) via ASP.NET Core Identity's <see cref="PasswordHasher{TUser}"/>,
/// as required by docs/SECURITY.md. Verification is constant-time. A malformed hash counts as a failed check.
/// </summary>
public sealed class IdentityCredentialHasher : ICredentialHasher
{
    private static readonly object HashOwner = new();
    private readonly PasswordHasher<object> _hasher = new();

    public string Hash(string secret)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);
        return _hasher.HashPassword(HashOwner, secret);
    }

    public CredentialCheck Verify(string hash, string secret)
    {
        if (string.IsNullOrEmpty(hash) || secret is null)
        {
            return CredentialCheck.Failed;
        }

        try
        {
            return _hasher.VerifyHashedPassword(HashOwner, hash, secret) switch
            {
                PasswordVerificationResult.Success => CredentialCheck.Success,
                PasswordVerificationResult.SuccessRehashNeeded => CredentialCheck.SuccessRehashNeeded,
                _ => CredentialCheck.Failed,
            };
        }
        catch (FormatException)
        {
            return CredentialCheck.Failed;
        }
    }
}
