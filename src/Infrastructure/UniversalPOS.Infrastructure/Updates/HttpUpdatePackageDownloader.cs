using System.Security.Cryptography;
using UniversalPOS.Application.Updates;

namespace UniversalPOS.Infrastructure.Updates;

/// <summary>
/// Streams the installer to the download folder while hashing it. Only a file whose SHA-256 (and size, when the manifest
/// gives one) matches is kept; anything else is deleted and reported, so a broken or swapped download is never run.
/// </summary>
public sealed class HttpUpdatePackageDownloader(HttpClient http, UpdateFeedOptions options) : IUpdatePackageDownloader
{
    /// <summary>Upper limit for any installer (the APK and the Windows setup are well under 200 MB).</summary>
    public const long MaxBytes = 500L * 1024 * 1024;

    public async Task<string> DownloadAsync(UpdateOffer offer, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(options.DownloadFolder);
        var target = Path.Combine(options.DownloadFolder, SafeFileName(offer));

        // Already downloaded earlier (e.g. the user pressed Later on the installer): reuse it if it still matches.
        if (File.Exists(target) && await HashOfAsync(target, cancellationToken) == offer.Sha256)
        {
            progress?.Report(1);
            return target;
        }

        var partial = target + ".part";
        try
        {
            using (var response = await http.GetAsync(offer.Download, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                var total = offer.Size > 0 ? offer.Size : response.Content.Headers.ContentLength ?? 0;
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long written = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    written += read;
                    if (written > MaxBytes || (offer.Size > 0 && written > offer.Size))
                    {
                        throw new UpdateIntegrityException("The download is larger than the update server says.");
                    }

                    sha.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    if (total > 0)
                    {
                        progress?.Report(Math.Min(1, (double)written / total));
                    }
                }

                if (offer.Size > 0 && written != offer.Size)
                {
                    throw new UpdateIntegrityException("The download is incomplete.");
                }

                if (Convert.ToHexStringLower(sha.GetHashAndReset()) != offer.Sha256)
                {
                    throw new UpdateIntegrityException("The downloaded file does not match the update server's checksum.");
                }
            }

            File.Move(partial, target, overwrite: true);
            progress?.Report(1);
            return target;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    /// <summary>Only letters, digits, dot, dash and underscore from the URL's last segment; never a path.</summary>
    private static string SafeFileName(UpdateOffer offer)
    {
        var name = Path.GetFileName(Uri.UnescapeDataString(offer.Download.AbsolutePath));
        var safe = new string(name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_').ToArray()).TrimStart('.');
        return string.IsNullOrEmpty(safe) ? $"update-{offer.Version}" : safe;
    }

    private static async Task<string> HashOfAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
