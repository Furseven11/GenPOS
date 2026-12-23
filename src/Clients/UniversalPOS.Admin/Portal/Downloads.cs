using System.Text.Json;
using System.Text.RegularExpressions;
using UniversalPOS.Contracts.Updates;

namespace UniversalPOS.Admin.Portal;

/// <param name="Platform"><see cref="UpdateManifest.Android"/> or <see cref="UpdateManifest.Windows"/>.</param>
public sealed record AppDownload(string Platform, string Name, string Version, string File, long Size, string Sha256, string? Notes = null, DateTimeOffset? PublishedAt = null)
{
    public string Url => "/updates/" + File;
}

/// <summary>The newest installers, from the update server's own <c>manifest.json</c> in <c>Portal:UpdatesPath</c>.</summary>
public sealed partial class AppDownloads(IConfiguration configuration)
{
    private static readonly (string Platform, string Name)[] Platforms =
        [(UpdateManifest.Android, "Android phone or POS terminal"), (UpdateManifest.Windows, "Windows PC")];

    /// <summary>Only files that are there in full: one that is still being copied to the server has another size than the manifest says.</summary>
    public async Task<IReadOnlyList<AppDownload>> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (configuration["Portal:UpdatesPath"] is not { Length: > 0 } folder)
        {
            return [];
        }

        try
        {
            await using var file = File.OpenRead(Path.Combine(folder, "manifest.json"));
            var manifest = await JsonSerializer.DeserializeAsync<UpdateManifest>(file, JsonSerializerOptions.Web, cancellationToken);
            var found = new List<AppDownload>();
            foreach (var (platform, name) in Platforms)
            {
                if (manifest?.Releases?.GetValueOrDefault(platform) is { File: { } fileName, Version: { } version } r && FileName().IsMatch(fileName)
                    && new FileInfo(Path.Combine(folder, fileName)) is { Exists: true } installer && installer.Length == r.Size)
                {
                    found.Add(new AppDownload(platform, name, version, fileName, r.Size, r.Sha256 ?? string.Empty, r.Notes, r.PublishedAt));
                }
            }

            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return []; // no release uploaded yet
        }
    }

    /// <summary>
    /// The same address as on the internet, for a portal opened without tm-edge in front (office network, port 5083).
    /// Gives out only the current installers, which are public there too: the app's update check reads them without signing in.
    /// </summary>
    public async Task<IResult> SendAsync(string file, CancellationToken cancellationToken)
    {
        var app = (await ReadAsync(cancellationToken)).FirstOrDefault(d => d.File == file);
        return app is null
            ? Results.NotFound()
            : Results.File(Path.GetFullPath(Path.Combine(configuration["Portal:UpdatesPath"]!, app.File)),
                app.Platform == UpdateManifest.Android ? "application/vnd.android.package-archive" : "application/octet-stream", app.File, enableRangeProcessing: true);
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*\.(apk|exe)\z")]
    private static partial Regex FileName();
}
