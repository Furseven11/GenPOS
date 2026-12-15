using System.Security.Cryptography;

namespace UniversalPOS.Application.Devices;

/// <summary>
/// A refused enrolment, token or cloud request. <see cref="ProblemType"/> is one of
/// <see cref="Contracts.Devices.DeviceProblemTypes"/>; messages are safe to show to the owner.
/// </summary>
public sealed class CloudRequestException : Exception
{
    public CloudRequestException(string problemType, int statusCode, string message) : base(message)
    {
        ProblemType = problemType;
        StatusCode = statusCode;
    }

    public CloudRequestException() : this(string.Empty, 500, "The cloud request failed.") { }

    public CloudRequestException(string message) : this(string.Empty, 500, message) { }

    public CloudRequestException(string message, Exception innerException) : base(message, innerException)
    {
        ProblemType = string.Empty;
        StatusCode = 503;
    }

    public string ProblemType { get; }

    public int StatusCode { get; }
}

/// <summary>Lifetimes for activation codes and device tokens. Bound from <c>Auth:DeviceTokens</c>.</summary>
public sealed class DeviceTokenOptions
{
    public const string Section = "Auth:DeviceTokens";

    public int AccessTokenMinutes { get; set; } = 10;

    public int RefreshTokenDays { get; set; } = 30;

    public int ActivationCodeHours { get; set; } = 24;

    public int NonceSeconds { get; set; } = 120;

    public void Validate()
    {
        if (AccessTokenMinutes is < 1 or > 15)
        {
            throw new InvalidOperationException("Auth:DeviceTokens:AccessTokenMinutes must be 1–15 (docs/SECURITY.md §3).");
        }

        if (RefreshTokenDays is < 1 or > 90 || ActivationCodeHours is < 1 or > 168 || NonceSeconds is < 30 or > 600)
        {
            throw new InvalidOperationException("Auth:DeviceTokens values are out of range.");
        }
    }
}

/// <summary>Random secrets and their stored hashes.</summary>
public static class CloudSecrets
{
    /// <summary>No 0/O/1/I/L/U, so codes read aloud or typed on a POS keypad are not confused.</summary>
    private const string CodeAlphabet = "23456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>12 characters ≈ 59 bits, shown as XXXX-XXXX-XXXX.</summary>
    public static string NewActivationCode()
    {
        Span<char> chars = stackalloc char[12];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];
        }

        var s = new string(chars);
        return $"{s[..4]}-{s[4..8]}-{s[8..]}";
    }

    /// <summary>256-bit random value, base64url.</summary>
    public static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string value) =>
        Base64Url(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value ?? string.Empty)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
