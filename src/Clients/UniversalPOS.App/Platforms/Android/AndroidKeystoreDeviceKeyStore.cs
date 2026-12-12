using Android.Security.Keystore;
using Java.Security;
using Java.Security.Spec;
using UniversalPOS.Application.Abstractions.Devices;

namespace UniversalPOS.App.Platforms;

/// <summary>
/// The device's cloud identity key: ECDSA P-256 generated inside the Android Keystore. The private key never
/// leaves the Keystore (hardware-backed where the device supports it). Signatures are DER (SHA256withECDSA),
/// the public key is X.509 SubjectPublicKeyInfo, as the Cloud API expects.
/// </summary>
public sealed class AndroidKeystoreDeviceKeyStore : IDeviceKeyStore
{
    private const string Provider = "AndroidKeyStore";
    private const string Alias = "upos.device.identity.v1";

    public Task<string> CreateKeyAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        var keyStore = Open();
        if (keyStore.ContainsAlias(Alias))
        {
            keyStore.DeleteEntry(Alias);
        }

        var generator = KeyPairGenerator.GetInstance(KeyProperties.KeyAlgorithmEc, Provider)
                        ?? throw new InvalidOperationException("EC key generation is not available on this device.");
        var builder = new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Sign);
        builder.SetAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"));
        builder.SetDigests(KeyProperties.DigestSha256);
        generator.Initialize(builder.Build());
        var pair = generator.GenerateKeyPair()
                   ?? throw new InvalidOperationException("The device key could not be created.");
        var encoded = pair.Public?.GetEncoded() ?? throw new InvalidOperationException("The device public key is missing.");
        return Convert.ToBase64String(encoded);
    }, cancellationToken);

    public Task<string?> GetPublicKeyAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        var encoded = Open().GetCertificate(Alias)?.PublicKey?.GetEncoded();
        return encoded is null ? null : Convert.ToBase64String(encoded);
    }, cancellationToken);

    public Task<byte[]> SignAsync(byte[] data, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(data);
        var entry = Open().GetEntry(Alias, null) as KeyStore.PrivateKeyEntry
                    ?? throw new InvalidOperationException("This device has no cloud identity key. Link the device again.");
        var signature = Signature.GetInstance("SHA256withECDSA")
                        ?? throw new InvalidOperationException("ECDSA signing is not available on this device.");
        signature.InitSign(entry.PrivateKey);
        signature.Update(data);
        return signature.Sign() ?? throw new InvalidOperationException("Signing failed.");
    }, cancellationToken);

    private static KeyStore Open()
    {
        var keyStore = KeyStore.GetInstance(Provider) ?? throw new InvalidOperationException("Android Keystore is not available.");
        keyStore.Load((KeyStore.ILoadStoreParameter?)null);
        return keyStore;
    }
}
