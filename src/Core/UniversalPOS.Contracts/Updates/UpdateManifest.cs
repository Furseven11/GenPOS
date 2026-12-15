namespace UniversalPOS.Contracts.Updates;

/// <summary>
/// <c>manifest.json</c> on the update server (https://pos.fourseventechnology.com/updates/manifest.json).
/// Written by <c>build/updates/New-UpdateManifest.ps1</c>; read by the app's update check.
/// <example>
/// { "schema": 1,
///   "releases": {
///     "android": { "version": "0.14.0", "file": "TindahanMatePOS-0.14.0-android.apk", "sha256": "…64 hex…", "size": 61234567,
///                  "minVersion": null, "notes": "E-wallet fixes", "publishedAt": "2026-12-15T05:00:00Z" },
///     "windows": { … } } }
/// </example>
/// </summary>
public sealed record UpdateManifest(int Schema, IReadOnlyDictionary<string, UpdateRelease>? Releases)
{
    public const int CurrentSchema = 1;

    public const string Android = "android";

    public const string Windows = "windows";
}

/// <summary>
/// One platform's latest release. <see cref="File"/> is a file name or URL, relative to the manifest's address.
/// Devices older than <see cref="MinVersion"/> are told the update is required (selling still works).
/// </summary>
public sealed record UpdateRelease(
    string Version,
    string File,
    string Sha256,
    long Size,
    string? MinVersion = null,
    string? Notes = null,
    DateTimeOffset? PublishedAt = null);
