using System.Text.Json;
using System.Text.RegularExpressions;
using UniversalPOS.Contracts.Updates;

namespace UniversalPOS.Admin.Portal;

public sealed record AppDownload(string Name, string Version, string Url);

/// <summary>The newest installers, from the update server's own <c>manifest.json</c> in <c>Portal:UpdatesPath</c>.</summary>
public sealed partial class AppDownloads(IConfiguration configuration)
{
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
            return manifest?.Releases is not { } releases ? [] : new[] { (UpdateManifest.Android, "Android phone or POS terminal"), (UpdateManifest.Windows, "Windows PC") }
                .Where(p => releases.TryGetValue(p.Item1, out var r) && FileName().IsMatch(r.File) && File.Exists(Path.Combine(folder, r.File)))
                .Select(p => new AppDownload(p.Item2, releases[p.Item1].Version, "/updates/" + releases[p.Item1].File)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return []; // no release uploaded yet
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*\.(apk|exe)$")]
    private static partial Regex FileName();
}
