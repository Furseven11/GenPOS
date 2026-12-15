using System.Security.Cryptography;
using UniversalPOS.Application.Abstractions.Devices;

namespace UniversalPOS.Infrastructure.Security;

/// <summary>Server side: verifies device signatures (ECDSA P-256, SHA-256, DER) against the enrolled public key.</summary>
public sealed class EcdsaDeviceSignatureVerifier : IDeviceSignatureVerifier
{
    public bool IsSupportedPublicKey(string publicKeySpkiBase64)
    {
        using var key = TryImport(publicKeySpkiBase64);
        return key is not null;
    }

    public bool Verify(string publicKeySpkiBase64, byte[] data, string signatureBase64)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var key = TryImport(publicKeySpkiBase64);
        if (key is null || !TryBase64(signatureBase64, out var signature))
        {
            return false;
        }

        try
        {
            return key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static ECDsa? TryImport(string spki)
    {
        if (!TryBase64(spki, out var bytes) || bytes.Length > 256)
        {
            return null;
        }

        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(bytes, out _);
            var p = key.ExportParameters(false);
            if (p.Curve.Oid?.Value != ECCurve.NamedCurves.nistP256.Oid.Value && p.Curve.Oid?.FriendlyName is not ("nistP256" or "ECDSA_P256"))
            {
                key.Dispose();
                return null;
            }

            return key;
        }
        catch (CryptographicException)
        {
            key.Dispose();
            return null;
        }
    }

    private static bool TryBase64(string? value, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var buffer = new byte[value.Length];
        if (!Convert.TryFromBase64String(value, buffer, out var written))
        {
            return false;
        }

        bytes = buffer[..written];
        return true;
    }
}

/// <summary>
/// Software P-256 key held in memory. For tests and development tools only; real devices use the Android Keystore or
/// Windows CNG implementations in the app, so the private key can't be copied off the device.
/// </summary>
public sealed class SoftwareDeviceKeyStore : IDeviceKeyStore, IDisposable
{
    private ECDsa? _key;

    public Task<string> CreateKeyAsync(CancellationToken cancellationToken = default)
    {
        _key?.Dispose();
        _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Task.FromResult(Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()));
    }

    public Task<string?> GetPublicKeyAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_key is null ? null : Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()));

    public Task<byte[]> SignAsync(byte[] data, CancellationToken cancellationToken = default) =>
        Task.FromResult((_key ?? throw new InvalidOperationException("No device key.")).SignData(data, HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence));

    public void Dispose() => _key?.Dispose();
}

/// <summary>In-memory credential vault for tests.</summary>
public sealed class InMemoryDeviceCredentialVault : IDeviceCredentialVault
{
    public StoredDeviceCredential? Stored { get; set; }

    public Task<StoredDeviceCredential?> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Stored);

    public Task SaveAsync(StoredDeviceCredential credential, CancellationToken cancellationToken = default)
    {
        Stored = credential;
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        Stored = null;
        return Task.CompletedTask;
    }
}
