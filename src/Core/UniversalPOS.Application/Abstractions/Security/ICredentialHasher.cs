namespace UniversalPOS.Application.Abstractions.Security;

public enum CredentialCheck
{
    Failed = 0,
    Success = 1,

    /// <summary>Correct, but hashed with old parameters; store a new hash.</summary>
    SuccessRehashNeeded = 2,
}

/// <summary>
/// Hashes PINs and passwords (PBKDF2 via ASP.NET Core Identity's PasswordHasher in Infrastructure).
/// Implementations must compare in constant time and never log the secret.
/// </summary>
public interface ICredentialHasher
{
    string Hash(string secret);

    CredentialCheck Verify(string hash, string secret);
}
