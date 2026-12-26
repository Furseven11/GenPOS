namespace UniversalPOS.Application.Abstractions.Devices;

public enum FingerprintSupport
{
    /// <summary>No fingerprint reader the app can trust (or not built for this platform). The screens show nothing about it.</summary>
    NotSupported = 0,

    /// <summary>There is a reader, but no finger is saved in the phone's own settings yet.</summary>
    NoFingerSaved = 1,

    Ready = 2,
}

/// <summary>The words on the phone's own fingerprint window.</summary>
public sealed record FingerprintPrompt(string Title, string Subtitle);

/// <summary>
/// Keeps one small secret that only a fingerprint saved in this phone can open again. The phone never tells the app which
/// finger was used, so the vault holds a single user's secret, never one per person.
/// </summary>
public interface IFingerprintVault
{
    FingerprintSupport GetSupport();

    /// <summary>
    /// Whose secret is inside, without asking for a finger. For showing the right button only: who may sign in is decided by
    /// what <see cref="OpenAsync"/> returns.
    /// </summary>
    Task<Guid?> GetUserIdAsync(CancellationToken cancellationToken = default);

    /// <summary>Asks for a finger and keeps the secret, replacing the old one only when it worked.</summary>
    /// <exception cref="FingerprintException">Cancelled, or the reader refused.</exception>
    Task SealAsync(Guid userId, byte[] secret, FingerprintPrompt prompt, CancellationToken cancellationToken = default);

    /// <summary>Asks for a finger and returns the secret.</summary>
    /// <exception cref="FingerprintException">Cancelled, refused, or the fingers saved in the phone changed.</exception>
    Task<byte[]> OpenAsync(FingerprintPrompt prompt, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}

public enum FingerprintFailure
{
    /// <summary>The user closed the window, chose the PIN, or did not touch the reader in time.</summary>
    Cancelled = 1,

    TooManyTries = 2,

    /// <summary>A finger was added to the phone (or all were removed), so the old secret can no longer be opened.</summary>
    FingersChanged = 3,

    Unavailable = 4,
}

public sealed class FingerprintException : Exception
{
    public FingerprintException(FingerprintFailure failure) : base($"Fingerprint: {failure}.") => Failure = failure;

    public FingerprintException(FingerprintFailure failure, Exception innerException)
        : base($"Fingerprint: {failure}.", innerException) => Failure = failure;

    public FingerprintException() : this(FingerprintFailure.Unavailable) { }

    public FingerprintException(string message) : base(message) => Failure = FingerprintFailure.Unavailable;

    public FingerprintException(string message, Exception innerException) : base(message, innerException) =>
        Failure = FingerprintFailure.Unavailable;

    public FingerprintFailure Failure { get; }
}

/// <summary>Platforms without fingerprint sign-in (Windows, tests).</summary>
public sealed class NoFingerprintVault : IFingerprintVault
{
    public FingerprintSupport GetSupport() => FingerprintSupport.NotSupported;

    public Task<Guid?> GetUserIdAsync(CancellationToken cancellationToken = default) => Task.FromResult<Guid?>(null);

    public Task SealAsync(Guid userId, byte[] secret, FingerprintPrompt prompt, CancellationToken cancellationToken = default) =>
        throw new FingerprintException(FingerprintFailure.Unavailable);

    public Task<byte[]> OpenAsync(FingerprintPrompt prompt, CancellationToken cancellationToken = default) =>
        throw new FingerprintException(FingerprintFailure.Unavailable);

    public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
