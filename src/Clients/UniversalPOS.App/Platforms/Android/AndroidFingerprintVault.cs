using System.Runtime.Versioning;
using Android.Content;
using Android.Content.PM;
using Android.Hardware.Biometrics;
using Android.OS;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using UniversalPOS.Application.Abstractions.Devices;

namespace UniversalPOS.App.Platforms;

/// <summary>
/// The secret is encrypted with an AES key in the Android Keystore that works once per accepted fingerprint, so the check is
/// done by the phone's secure hardware and not by an "OK" the app has to believe. Android destroys the key when a finger is
/// added. Only strong (class 3) readers can unlock such a key. Android 10 and later.
/// </summary>
public sealed class AndroidFingerprintVault : IFingerprintVault
{
    private const string Provider = "AndroidKeyStore";
    private const string AliasPrefix = "upos.fingerprint.";
    private const string StorageKey = "upos.fingerprint.v1";
    private const string Transformation = "AES/GCM/NoPadding";
    private const int TagBits = 128;

    public FingerprintSupport GetSupport()
    {
        var context = global::Android.App.Application.Context;
        if (!OperatingSystem.IsAndroidVersionAtLeast(29)
            || context.PackageManager?.HasSystemFeature(PackageManager.FeatureFingerprint) != true
            || context.GetSystemService(Context.BiometricService) is not BiometricManager manager)
        {
            return FingerprintSupport.NotSupported;
        }

        var answer = OperatingSystem.IsAndroidVersionAtLeast(30)
            ? manager.CanAuthenticate((int)BiometricManagerAuthenticators.BiometricStrong)
            : manager.CanAuthenticate();
        return answer switch
        {
            BiometricCode.Success => FingerprintSupport.Ready,
            BiometricCode.ErrorNoneEnrolled => FingerprintSupport.NoFingerSaved,
            _ => FingerprintSupport.NotSupported,
        };
    }

    public async Task<Guid?> GetUserIdAsync(CancellationToken cancellationToken = default) => (await ReadAsync())?.UserId;

    public async Task SealAsync(Guid userId, byte[] secret, FingerprintPrompt prompt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(prompt);
        var old = await ReadAsync();
        var alias = AliasPrefix + Guid.NewGuid().ToString("N");
        try
        {
            var cipher = await Task.Run(() => NewKeyCipher(alias), cancellationToken);
            var accepted = await AskAsync(cipher, prompt, cancellationToken);
            var sealedSecret = accepted.DoFinal(secret);
            var iv = accepted.GetIV();
            if (sealedSecret is null || iv is null)
            {
                throw new FingerprintException(FingerprintFailure.Unavailable);
            }

            await SecureStorage.Default.SetAsync(StorageKey,
                string.Join('|', alias, userId.ToString("N"), Convert.ToBase64String(iv), Convert.ToBase64String(sealedSecret)));
        }
        catch (Exception ex)
        {
            DeleteKey(alias);
            if (ex is GeneralSecurityException or ProviderException)
            {
                throw new FingerprintException(FingerprintFailure.Unavailable, ex);
            }

            throw;
        }

        if (old is not null)
        {
            DeleteKey(old.Alias);
        }
    }

    public async Task<byte[]> OpenAsync(FingerprintPrompt prompt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var kept = await ReadAsync() ?? throw new FingerprintException(FingerprintFailure.FingersChanged);
        try
        {
            var cipher = await Task.Run(() => OpeningCipher(kept), cancellationToken);
            var accepted = await AskAsync(cipher, prompt, cancellationToken);
            return accepted.DoFinal(kept.Sealed) ?? throw new FingerprintException(FingerprintFailure.Unavailable);
        }
        catch (Exception ex) when (ex is KeyPermanentlyInvalidatedException or UnrecoverableKeyException)
        {
            throw new FingerprintException(FingerprintFailure.FingersChanged, ex);
        }
        catch (Exception ex) when (ex is GeneralSecurityException or ProviderException)
        {
            throw new FingerprintException(FingerprintFailure.Unavailable, ex);
        }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        var kept = await ReadAsync();
        SecureStorage.Default.Remove(StorageKey);
        if (kept is not null)
        {
            DeleteKey(kept.Alias);
        }
    }

    private static Cipher NewKeyCipher(string alias)
    {
        var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, Provider)
                        ?? throw new FingerprintException(FingerprintFailure.Unavailable);
        var spec = new KeyGenParameterSpec.Builder(alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt);
        spec.SetBlockModes(KeyProperties.BlockModeGcm);
        spec.SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone);
        spec.SetKeySize(256);
        spec.SetUserAuthenticationRequired(true);
        spec.SetInvalidatedByBiometricEnrollment(true);
        generator.Init(spec.Build());
        var key = generator.GenerateKey();
        var cipher = NewCipher();
        cipher.Init(CipherMode.EncryptMode, key);
        return cipher;
    }

    private static Cipher OpeningCipher(Kept kept)
    {
        var key = OpenKeyStore().GetKey(kept.Alias, null) ?? throw new FingerprintException(FingerprintFailure.FingersChanged);
        var cipher = NewCipher();
        cipher.Init(CipherMode.DecryptMode, key, new GCMParameterSpec(TagBits, kept.Iv));
        return cipher;
    }

    private static Cipher NewCipher() =>
        Cipher.GetInstance(Transformation) ?? throw new FingerprintException(FingerprintFailure.Unavailable);

    /// <summary>Android's own window. Returns the cipher the accepted finger unlocked, good for one use.</summary>
    private static Task<Cipher> AskAsync(Cipher cipher, FingerprintPrompt prompt, CancellationToken cancellationToken) =>
        MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(29) || Platform.CurrentActivity is not { MainExecutor: { } executor } activity)
            {
                throw new FingerprintException(FingerprintFailure.Unavailable);
            }

            var answer = new Answer();
            using var cancel = new CancellationSignal();
            var builder = new BiometricPrompt.Builder(activity)
                .SetTitle(prompt.Title)
                .SetSubtitle(prompt.Subtitle)
                .SetNegativeButton("Use PIN", executor, new UsePin(answer));
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                builder.SetAllowedAuthenticators((int)BiometricManagerAuthenticators.BiometricStrong);
            }

            using var window = builder.Build();
            using var stop = cancellationToken.Register(cancel.Cancel);
            window.Authenticate(new BiometricPrompt.CryptoObject(cipher), cancel, executor, answer);
            return await answer.Result;
        });

    private static KeyStore OpenKeyStore()
    {
        var keyStore = KeyStore.GetInstance(Provider) ?? throw new FingerprintException(FingerprintFailure.Unavailable);
        keyStore.Load((KeyStore.ILoadStoreParameter?)null);
        return keyStore;
    }

    /// <summary>A key left behind is harmless (its secret is gone), so failing to delete it stops nothing.</summary>
    private static void DeleteKey(string alias)
    {
        try
        {
            OpenKeyStore().DeleteEntry(alias);
        }
        catch (Exception ex) when (ex is GeneralSecurityException or ProviderException)
        {
            global::Android.Util.Log.Warn("TindahanMate", "An old fingerprint key could not be deleted.");
        }
    }

    private static async Task<Kept?> ReadAsync()
    {
        var parts = (await SecureStorage.Default.GetAsync(StorageKey))?.Split('|');
        return parts is [var alias, var user, var iv, var sealedSecret] && Guid.TryParse(user, out var userId)
            ? new Kept(alias, userId, Convert.FromBase64String(iv), Convert.FromBase64String(sealedSecret))
            : null;
    }

    private sealed record Kept(string Alias, Guid UserId, byte[] Iv, byte[] Sealed);

    /// <summary>One wrong touch is not an answer: Android's window stays open and says so itself.</summary>
    [SupportedOSPlatform("android29.0")]
    private sealed class Answer : BiometricPrompt.AuthenticationCallback
    {
        private readonly TaskCompletionSource<Cipher> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<Cipher> Result => _result.Task;

        public void Fail(FingerprintFailure failure) => _result.TrySetException(new FingerprintException(failure));

        public override void OnAuthenticationSucceeded(BiometricPrompt.AuthenticationResult? result)
        {
            if (result?.CryptoObject?.Cipher is { } cipher)
            {
                _result.TrySetResult(cipher);
            }
            else
            {
                Fail(FingerprintFailure.Unavailable);
            }
        }

        public override void OnAuthenticationError(BiometricErrorCode errorCode, Java.Lang.ICharSequence? errString) => Fail(errorCode switch
        {
            BiometricErrorCode.Canceled or BiometricErrorCode.UserCanceled or BiometricErrorCode.Timeout => FingerprintFailure.Cancelled,
            BiometricErrorCode.Lockout or BiometricErrorCode.LockoutPermanent => FingerprintFailure.TooManyTries,
            _ => FingerprintFailure.Unavailable,
        });
    }

    [SupportedOSPlatform("android29.0")]
    private sealed class UsePin(Answer answer) : Java.Lang.Object, IDialogInterfaceOnClickListener
    {
        public void OnClick(IDialogInterface? dialog, int which) => answer.Fail(FingerprintFailure.Cancelled);
    }
}
