using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace UniversalPOS.Infrastructure.SelfOrdering;

/// <summary>What a sealed message says before its body: a request has a method and path, a reply a status and type.</summary>
internal sealed record SealedHead(string? Method = null, string? Path = null, string? IfNoneMatch = null, int Status = 0, string? Type = null,
    string? ETag = null, string? Cache = null);

/// <summary>
/// Encrypted messages between kiosk and till (docs/SPRINT-19.md §2): AES-256-GCM, so nobody can read or change them without the key.
/// Layout: nonce (12) | tag (16) | encrypted (length of the head (4) | head as JSON | body). The context says what the message is for,
/// so one message can't pass for another.
/// </summary>
internal static class KioskSeal
{
    public const int NonceLength = 12;
    private const int TagLength = 16;
    private const int Overhead = NonceLength + TagLength;

    public static byte[] Seal(byte[] key, ReadOnlySpan<byte> context, SealedHead head, ReadOnlySpan<byte> body)
    {
        var headJson = JsonSerializer.SerializeToUtf8Bytes(head, SelfOrderServer.Json);
        var plain = new byte[4 + headJson.Length + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(plain, headJson.Length);
        headJson.CopyTo(plain, 4);
        body.CopyTo(plain.AsSpan(4 + headJson.Length));

        var message = new byte[Overhead + plain.Length];
        var nonce = message.AsSpan(0, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagLength);
        aes.Encrypt(nonce, plain, message.AsSpan(Overhead), message.AsSpan(NonceLength, TagLength), context);
        return message;
    }

    /// <summary>Null when the message was not made with this key for this context, or was changed on the way.</summary>
    public static (SealedHead Head, byte[] Body)? Open(byte[] key, ReadOnlySpan<byte> context, ReadOnlySpan<byte> message)
    {
        if (message.Length < Overhead + 4)
        {
            return null;
        }

        var plain = new byte[message.Length - Overhead];
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Decrypt(message[..NonceLength], message[Overhead..], message.Slice(NonceLength, TagLength), plain, context);
        }
        catch (CryptographicException)
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(plain);
        return length < 0 || length > plain.Length - 4 || JsonSerializer.Deserialize<SealedHead>(plain.AsSpan(4, length), SelfOrderServer.Json) is not { } head
            ? null : (head, plain[(4 + length)..]);
    }
}

/// <summary>
/// The keys of one kiosk for one "round" of the till. The till makes a new random round at every start and now and then in between, so
/// a message recorded earlier means nothing later. Each direction has its own key.
/// </summary>
internal sealed class KioskKeys
{
    private readonly byte[] _toTill;
    private readonly byte[] _toKiosk;
    private readonly byte[] _context;

    public KioskKeys(Guid kioskId, string key, byte[] round)
    {
        var secret = Convert.FromHexString(key);
        _toTill = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, round, "kiosk to till v1"u8.ToArray());
        _toKiosk = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, round, "till to kiosk v1"u8.ToArray());
        _context = [.. kioskId.ToByteArray(), .. round];
    }

    public byte[] SealRequest(SealedHead head, ReadOnlySpan<byte> body) => KioskSeal.Seal(_toTill, _context, head, body);

    public (SealedHead Head, byte[] Body)? OpenRequest(ReadOnlySpan<byte> message) => KioskSeal.Open(_toTill, _context, message);

    /// <summary>A reply is tied to its request by the request's nonce, so an old reply can't be given to a new question.</summary>
    public byte[] SealReply(ReadOnlySpan<byte> requestNonce, SealedHead head, ReadOnlySpan<byte> body) =>
        KioskSeal.Seal(_toKiosk, [.. _context, .. requestNonce], head, body);

    public (SealedHead Head, byte[] Body)? OpenReply(ReadOnlySpan<byte> requestNonce, ReadOnlySpan<byte> message) =>
        KioskSeal.Open(_toKiosk, [.. _context, .. requestNonce], message);
}

/// <summary>One round of the till: its random id and every message it already took, so the same message never counts twice.</summary>
internal sealed class TillRound
{
    public const int Length = 16;
    private const int MaxMessages = 50_000;
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);

    private readonly HashSet<string> _taken = [];
    private readonly long _startedAt = Environment.TickCount64;

    public byte[] Id { get; } = RandomNumberGenerator.GetBytes(Length);

    public bool IsOver
    {
        get
        {
            lock (_taken)
            {
                return _taken.Count >= MaxMessages || Environment.TickCount64 - _startedAt > MaxAge.TotalMilliseconds;
            }
        }
    }

    /// <summary>False when this message came before. Call it only for messages made with a right key.</summary>
    public bool Take(ReadOnlySpan<byte> nonce)
    {
        lock (_taken)
        {
            return _taken.Add(Convert.ToHexString(nonce));
        }
    }
}

/// <summary>Counts what comes from devices that are not paired kiosks, and blocks an address that keeps trying.</summary>
internal sealed class IntruderGuard(Func<DateTimeOffset> now)
{
    public const int MaxStrikes = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan BlockTime = TimeSpan.FromMinutes(10);
    private const int MaxAddresses = 1_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<System.Net.IPAddress, (int Strikes, DateTimeOffset Since, DateTimeOffset Until)> _seen = [];

    public bool IsBlocked(System.Net.IPAddress address)
    {
        lock (_gate)
        {
            return _seen.TryGetValue(address, out var s) && now() < s.Until;
        }
    }

    /// <summary>True when this strike is the one that gets the address blocked.</summary>
    public bool Strike(System.Net.IPAddress address)
    {
        lock (_gate)
        {
            var time = now();
            if (_seen.Count >= MaxAddresses)
            {
                foreach (var old in _seen.Where(x => time >= x.Value.Until && time - x.Value.Since > Window).Select(x => x.Key).ToList())
                {
                    _seen.Remove(old);
                }
            }

            var s = _seen.TryGetValue(address, out var before) && time - before.Since <= Window && time >= before.Since ? before : (0, time, DateTimeOffset.MinValue);
            var blocked = s.Item1 + 1 == MaxStrikes;
            _seen[address] = (s.Item1 + 1, s.Item2, blocked ? time + BlockTime : s.Item3);
            return blocked;
        }
    }

    public void Forgive()
    {
        lock (_gate)
        {
            _seen.Clear();
        }
    }
}
