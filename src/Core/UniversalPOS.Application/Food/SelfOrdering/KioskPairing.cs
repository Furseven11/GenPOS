using System.Security.Cryptography;
using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.Application.Food.SelfOrdering;

/// <summary>
/// The one-time code that lets a kiosk in (docs/SPRINT-19.md §2): six digits, ten minutes, one use, five wrong tries. Kept in memory
/// only, so closing the app cancels it.
/// </summary>
public sealed class KioskPairing(IClock clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public const int MaxTries = 5;

    private readonly Lock _gate = new();
    private string? _code;
    private DateTimeOffset _expiresAt;
    private int _tries;
    private Actor? _by;

    internal PairingCode New(Actor by)
    {
        lock (_gate)
        {
            _code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
            _expiresAt = clock.UtcNow + Lifetime;
            _tries = 0;
            _by = by;
            return new PairingCode(_code, _expiresAt);
        }
    }

    /// <summary>Who made the code, when it is right; it can't be used again then. Null when it is wrong, old or tried too often.</summary>
    internal Actor? Use(string? code)
    {
        lock (_gate)
        {
            if (_code is not { } expected || clock.UtcNow >= _expiresAt || ++_tries > MaxTries)
            {
                _code = null;
                return null;
            }

            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(code?.Trim() ?? string.Empty)))
            {
                return null;
            }

            _code = null;
            return _by;
        }
    }
}

/// <summary>A kiosk's key: 256 random bits. Only the kiosk has it; the till keeps the SHA-256.</summary>
internal static class KioskKey
{
    public static string New() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    public static bool Matches(string hash, string key) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(Hash(key)));
}
