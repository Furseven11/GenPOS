using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Contracts.Updates;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Application.Updates;

public enum UpdateCheckState
{
    /// <summary>No update address configured: the check is off.</summary>
    NotConfigured,

    /// <summary>Offline or the server did not answer. Try again later.</summary>
    Unreachable,

    /// <summary>The server answered with something that is not a usable manifest.</summary>
    Invalid,

    UpToDate,

    Available,
}

/// <summary>An update this device can install.</summary>
public sealed record UpdateOffer(string Version, Uri Download, string Sha256, long Size, string? Notes, bool Required);

public sealed record UpdateCheckResult(UpdateCheckState State, UpdateOffer? Offer, DateTimeOffset CheckedAt, string? Detail = null);

/// <summary>
/// Compares this device's version with the update server's manifest. Only ever offers a newer version (no downgrades),
/// only over https in release builds, and only with a SHA-256 so the download can be verified.
/// </summary>
public sealed class UpdateChecker(IUpdateFeed feed, UpdateFeedOptions options, IClock clock)
{
    public async Task<UpdateCheckResult> CheckAsync(DevicePlatform platform, string currentVersion, CancellationToken cancellationToken = default)
    {
        if (options.ManifestUrl is not { } manifestUrl)
        {
            return new(UpdateCheckState.NotConfigured, null, clock.UtcNow);
        }

        if (!IsAllowedScheme(manifestUrl))
        {
            return new(UpdateCheckState.Invalid, null, clock.UtcNow, "The update address must use https.");
        }

        var response = await feed.GetManifestAsync(manifestUrl, cancellationToken);
        if (response.Status == UpdateFeedStatus.Unreachable)
        {
            return new(UpdateCheckState.Unreachable, null, clock.UtcNow, response.Detail);
        }

        var key = platform switch
        {
            DevicePlatform.Android => UpdateManifest.Android,
            DevicePlatform.Windows => UpdateManifest.Windows,
            _ => null,
        };
        if (response.Manifest is not { Schema: UpdateManifest.CurrentSchema } manifest || key is null)
        {
            return Invalid(response.Detail ?? "Unknown manifest format.");
        }

        if (manifest.Releases is null || !manifest.Releases.TryGetValue(key, out var release) || release is null)
        {
            // Nothing published for this platform yet.
            return new(UpdateCheckState.UpToDate, null, clock.UtcNow);
        }

        if (!AppVersion.TryParse(release.Version, out var latest))
        {
            return Invalid($"Release version '{release.Version}' is not X.Y.Z.");
        }

        if (!AppVersion.TryParse(currentVersion, out var current))
        {
            return Invalid($"This app's version '{currentVersion}' is not X.Y.Z.");
        }

        if (latest <= current)
        {
            return new(UpdateCheckState.UpToDate, null, clock.UtcNow);
        }

        if (!IsSha256(release.Sha256))
        {
            return Invalid("The release has no valid SHA-256.");
        }

        if (string.IsNullOrWhiteSpace(release.File) || !Uri.TryCreate(manifestUrl, release.File, out var download) || !IsAllowedScheme(download))
        {
            return Invalid("The release file address is missing or not https.");
        }

        var required = release.MinVersion is { } min && AppVersion.TryParse(min, out var minimum) && current < minimum;
        var offer = new UpdateOffer(AppVersion.Format(latest), download, release.Sha256.ToLowerInvariant(), release.Size,
            string.IsNullOrWhiteSpace(release.Notes) ? null : release.Notes.Trim(), required);
        return new(UpdateCheckState.Available, offer, clock.UtcNow);
    }

    private UpdateCheckResult Invalid(string detail) => new(UpdateCheckState.Invalid, null, clock.UtcNow, detail);

    private bool IsAllowedScheme(Uri uri) =>
        uri.IsAbsoluteUri && (uri.Scheme == Uri.UriSchemeHttps || (options.AllowHttp && uri.Scheme == Uri.UriSchemeHttp));

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

/// <summary>X.Y.Z app versions. Windows reports four parts (0.13.0.0); the fourth is ignored.</summary>
public static class AppVersion
{
    public static bool TryParse(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        var parts = (text ?? string.Empty).Trim().TrimStart('v', 'V').Split('-', '+')[0].Split('.');
        if (parts.Length is < 1 or > 4)
        {
            return false;
        }

        var numbers = new int[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                return false;
            }

            if (i < 3)
            {
                numbers[i] = n;
            }
        }

        version = new Version(numbers[0], numbers[1], numbers[2]);
        return true;
    }

    public static string Format(Version version) => $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";
}
