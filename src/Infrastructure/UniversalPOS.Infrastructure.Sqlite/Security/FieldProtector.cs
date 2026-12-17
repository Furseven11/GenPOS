using System.Security.Cryptography;
using System.Text;
using UniversalPOS.Application.Abstractions.Security;

namespace UniversalPOS.Infrastructure.Sqlite.Security;

/// <summary>
/// Field-level encryption for sensitive personal data (docs/SECURITY.md): AES-256-GCM with a random 96-bit nonce per value,
/// stored as <c>v1:base64(nonce | ciphertext | tag)</c>. Lookups are HMAC-SHA256 with a second key derived from the same
/// per-device master key (HKDF), which is kept in the platform key store, never in the database.
/// </summary>
public sealed class FieldProtector(ILocalKeyStore keyStore) : IFieldProtector, IDisposable
{
    public const string KeyName = "universalpos.field.key.v1";
    private const string Prefix = "v1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (byte[] Enc, byte[] Mac)? _keys;

    public async Task<string> ProtectAsync(string plainText, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plainText);
        var (enc, _) = await KeysAsync(cancellationToken);
        var plain = Encoding.UTF8.GetBytes(plainText);
        var output = new byte[NonceSize + plain.Length + TagSize];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(enc, TagSize);
        aes.Encrypt(nonce, plain, output.AsSpan(NonceSize, plain.Length), output.AsSpan(NonceSize + plain.Length, TagSize));
        return Prefix + Convert.ToBase64String(output);
    }

    public async Task<string> UnprotectAsync(string protectedText, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(protectedText);
        if (!protectedText.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new CryptographicException("Unknown protected value format.");
        }

        var data = Convert.FromBase64String(protectedText[Prefix.Length..]);
        if (data.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("Protected value is too short.");
        }

        var (enc, _) = await KeysAsync(cancellationToken);
        var cipherLength = data.Length - NonceSize - TagSize;
        var plain = new byte[cipherLength];
        using var aes = new AesGcm(enc, TagSize);
        aes.Decrypt(data.AsSpan(0, NonceSize), data.AsSpan(NonceSize, cipherLength), data.AsSpan(NonceSize + cipherLength, TagSize), plain);
        return Encoding.UTF8.GetString(plain);
    }

    public async Task<string> LookupAsync(string purpose, string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(purpose);
        ArgumentNullException.ThrowIfNull(value);
        var (_, mac) = await KeysAsync(cancellationToken);
        return Convert.ToHexStringLower(HMACSHA256.HashData(mac, Encoding.UTF8.GetBytes(purpose + "\u001f" + value)));
    }

    /// <summary>Drops the cached keys so the next use reads the key store again (after a restore replaced the key).</summary>
    internal void ForgetKeys() => _keys = null;

    public void Dispose() => _gate.Dispose();

    private async Task<(byte[] Enc, byte[] Mac)> KeysAsync(CancellationToken ct)
    {
        if (_keys is { } cached)
        {
            return cached;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (_keys is { } again)
            {
                return again;
            }

            var stored = await keyStore.GetAsync(KeyName, ct);
            byte[] master;
            if (string.IsNullOrEmpty(stored))
            {
                master = RandomNumberGenerator.GetBytes(32);
                await keyStore.SetAsync(KeyName, Convert.ToBase64String(master), ct);
            }
            else
            {
                master = Convert.FromBase64String(stored);
            }

            var enc = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, info: Encoding.ASCII.GetBytes("upos-field-enc-v1"));
            var mac = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, info: Encoding.ASCII.GetBytes("upos-field-lookup-v1"));
            _keys = (enc, mac);
            return (enc, mac);
        }
        finally
        {
            _gate.Release();
        }
    }
}
