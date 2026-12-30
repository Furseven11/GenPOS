using UniversalPOS.Application.Sync;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Infrastructure.Sqlite.Sync;

/// <summary>The photos folder of the app, where the pictures taken on the device are too.</summary>
internal sealed class ProductPictureFiles(SqliteDatabaseOptions options) : IProductPictureFiles
{
    public bool Exists(string file) => File.Exists(At(file));

    public async Task<byte[]?> ReadAsync(string file, CancellationToken cancellationToken = default) =>
        Exists(file) ? await File.ReadAllBytesAsync(At(file), cancellationToken) : null;

    public async Task WriteAsync(string file, byte[] content, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(options.Photos);
        var part = At("." + file); // backups leave out files that start with a dot
        await File.WriteAllBytesAsync(part, content, cancellationToken);
        File.Move(part, At(file), overwrite: true);
    }

    public void Delete(string file)
    {
        try
        {
            File.Delete(At(file));
        }
        catch (IOException)
        {
            // Still open on the screen (Windows); a small file stays behind.
        }
    }

    private string At(string file) => Path.Combine(options.Photos, Path.GetFileName(file));
}
