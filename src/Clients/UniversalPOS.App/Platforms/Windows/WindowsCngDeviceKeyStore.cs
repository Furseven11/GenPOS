using System.Security.Cryptography;
using UniversalPOS.App.Services;
using UniversalPOS.Application.Abstractions.Devices;

namespace UniversalPOS.App.Platforms;

/// <summary>
/// The device's cloud identity key on Windows: a non-exportable ECDSA P-256 key persisted by the Microsoft
/// software key storage provider for the current Windows user. Signatures are DER, the public key is SPKI.
/// </summary>
public sealed class WindowsCngDeviceKeyStore : IDeviceKeyStore
{
    private const string KeyName = AppEdition.WindowsDeviceKeyName;

    public Task<string> CreateKeyAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        var parameters = new CngKeyCreationParameters
        {
            ExportPolicy = CngExportPolicies.None,
            KeyCreationOptions = CngKeyCreationOptions.OverwriteExistingKey,
            Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
        };
        using var key = CngKey.Create(CngAlgorithm.ECDsaP256, KeyName, parameters);
        using var ecdsa = new ECDsaCng(key);
        return Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
    }, cancellationToken);

    public Task<string?> GetPublicKeyAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        if (!CngKey.Exists(KeyName, CngProvider.MicrosoftSoftwareKeyStorageProvider))
        {
            return null;
        }

        using var key = CngKey.Open(KeyName, CngProvider.MicrosoftSoftwareKeyStorageProvider);
        using var ecdsa = new ECDsaCng(key);
        return (string?)Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
    }, cancellationToken);

    public Task<byte[]> SignAsync(byte[] data, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!CngKey.Exists(KeyName, CngProvider.MicrosoftSoftwareKeyStorageProvider))
        {
            throw new InvalidOperationException("This device has no cloud identity key. Link the device again.");
        }

        using var key = CngKey.Open(KeyName, CngProvider.MicrosoftSoftwareKeyStorageProvider);
        using var ecdsa = new ECDsaCng(key);
        return ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }, cancellationToken);
}
