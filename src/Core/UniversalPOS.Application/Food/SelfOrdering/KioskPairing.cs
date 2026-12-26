using System.Security.Cryptography;
using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.Application.Food.SelfOrdering;

/// <summary>
/// The one-time code that lets a kiosk in (docs/SPRINT-19.md §2): twelve characters, ten minutes, one use. It is long because the
/// first message between kiosk and till is encrypted with it: someone who records that message must not be able to try all codes.
/// Kept in memory only, so closing the app cancels it.
/// </summary>
public sealed class KioskPairing(IClock clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private const int Iterations = 100_000;

    private readonly Lock _gate = new();
    private string? _code;
    private byte[]? _key;
    private DateTimeOffset _madeAt = DateTimeOffset.MinValue;
    private DateTimeOffset _expiresAt;
    private Actor? _by;

    /// <summary>When the last code was made. The till gives blocked devices a new chance then: someone is adding a kiosk.</summary>
    public DateTimeOffset MadeAt
    {
        get
        {
            lock (_gate)
            {
                return _madeAt;
            }
        }
    }

    internal PairingCode New(Actor by)
    {
        var shown = CloudSecrets.NewActivationCode();
        var code = Clean(shown);
        var key = KeyFor(code);
        lock (_gate)
        {
            (_code, _key, _by) = (code, key, by);
            _madeAt = clock.UtcNow;
            _expiresAt = _madeAt + Lifetime;
            return new PairingCode(shown, _expiresAt);
        }
    }

    /// <summary>The key of the code that is open now, or null.</summary>
    public byte[]? CurrentKey()
    {
        lock (_gate)
        {
            return _code is not null && clock.UtcNow < _expiresAt ? _key : null;
        }
    }

    /// <summary>The key both sides make from the code. Slow on purpose.</summary>
    public static byte[] KeyFor(string? code) =>
        Rfc2898DeriveBytes.Pbkdf2(Clean(code), "TindahanMate kiosk code v1"u8, Iterations, HashAlgorithmName.SHA256, 32);

    /// <summary>Who made the code, when it is right; it can't be used again then. Null when it is wrong or old.</summary>
    internal Actor? Use(string? code)
    {
        lock (_gate)
        {
            if (_code is not { } expected || clock.UtcNow >= _expiresAt
                || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(Clean(code))))
            {
                return null;
            }

            (_code, _key) = (null, null);
            return _by;
        }
    }

    /// <summary>As typed: small letters, spaces and dashes don't matter.</summary>
    private static string Clean(string? code) => new((code ?? string.Empty).Where(char.IsAsciiLetterOrDigit).Take(40).Select(char.ToUpperInvariant).ToArray());
}

/// <summary>How many orders one kiosk may send in a short time. A person needs longer than this; a program does not.</summary>
public sealed class KioskOrderPace(IClock clock)
{
    public const int MaxOrders = 12;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, List<DateTimeOffset>> _sent = [];

    internal bool MaySend(Guid kioskId)
    {
        lock (_gate)
        {
            return Recent(kioskId).Count < MaxOrders;
        }
    }

    internal void Sent(Guid kioskId)
    {
        lock (_gate)
        {
            Recent(kioskId).Add(clock.UtcNow);
        }
    }

    private List<DateTimeOffset> Recent(Guid kioskId)
    {
        if (!_sent.TryGetValue(kioskId, out var times))
        {
            _sent[kioskId] = times = [];
        }

        var now = clock.UtcNow;
        times.RemoveAll(t => t <= now - Window || t > now);
        return times;
    }
}
