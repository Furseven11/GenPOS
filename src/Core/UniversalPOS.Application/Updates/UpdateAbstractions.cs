using UniversalPOS.Contracts.Updates;

namespace UniversalPOS.Application.Updates;

/// <summary>Where the app looks for updates. <see cref="ManifestUrl"/> null turns the update check off.</summary>
public sealed class UpdateFeedOptions
{
    public Uri? ManifestUrl { get; init; }

    /// <summary>Plain http for the manifest and files. Debug builds only (a test server on the PC); release builds use https.</summary>
    public bool AllowHttp { get; init; }

    /// <summary>Folder for downloaded installers (the app's cache folder).</summary>
    public string DownloadFolder { get; init; } = Path.GetTempPath();
}

/// <summary>Reads <c>manifest.json</c> from the update server.</summary>
public interface IUpdateFeed
{
    /// <summary>The manifest, or a failure (offline, server error, not JSON). Never throws for network errors.</summary>
    Task<UpdateFeedResponse> GetManifestAsync(Uri manifestUrl, CancellationToken cancellationToken = default);
}

public enum UpdateFeedStatus
{
    Ok,
    Unreachable,
    Invalid,
}

public sealed record UpdateFeedResponse(UpdateFeedStatus Status, UpdateManifest? Manifest, string? Detail = null);

/// <summary>Downloads an installer and checks its SHA-256 against the manifest before anyone can run it.</summary>
public interface IUpdatePackageDownloader
{
    /// <summary>Returns the path of the verified file. Throws <see cref="UpdateIntegrityException"/> when the file does not match.</summary>
    Task<string> DownloadAsync(UpdateOffer offer, IProgress<double>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>The downloaded file is not the one the manifest describes (wrong hash or size). It has been deleted.</summary>
public sealed class UpdateIntegrityException(string message) : Exception(message);
