using System.Globalization;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <summary>
/// The pictures as files in one folder per business, shared by the portal and the API (the tm-pictures volume). Not part of any backup.
/// A question for a picture is an empty file next to them, so both programs see it.
/// </summary>
/// <param name="path">Null outside the server: a folder for temporary files.</param>
public sealed class PictureShelf(string? path) : IPictureShelf
{
    private const string Picture = ".jpg";
    private const string Question = ".want";
    private const string Part = ".part";

    private static readonly TimeSpan AskAgain = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Forget = TimeSpan.FromDays(1);

    private readonly string _root = string.IsNullOrWhiteSpace(path) ? Path.Combine(Path.GetTempPath(), "tindahanmate-pictures") : path;

    public async Task<byte[]?> ReadAsync(Guid tenantId, PictureKey picture, CancellationToken cancellationToken = default)
    {
        try
        {
            return await File.ReadAllBytesAsync(At(tenantId, picture, Picture), cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public bool Has(Guid tenantId, PictureKey picture) => File.Exists(At(tenantId, picture, Picture));

    public async Task PutAsync(Guid tenantId, PictureKey picture, byte[] content, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Folder(tenantId));
        var part = Path.Combine(Folder(tenantId), Guid.NewGuid().ToString("N") + Part);
        await File.WriteAllBytesAsync(part, content, cancellationToken);
        File.Move(part, At(tenantId, picture, Picture), overwrite: true);
        File.Delete(At(tenantId, picture, Question));
    }

    public int Count(Guid tenantId) => Files(tenantId, Picture).Count();

    public bool Want(Guid tenantId, PictureKey picture)
    {
        Directory.CreateDirectory(Folder(tenantId));
        var file = new FileInfo(At(tenantId, picture, Question));
        if (file.Exists && DateTime.UtcNow - file.LastWriteTimeUtc < AskAgain)
        {
            return false;
        }

        File.WriteAllBytes(file.FullName, []);
        return true;
    }

    public IReadOnlyList<PictureKey> Wanted(Guid tenantId) =>
        Files(tenantId, Question).Where(f => DateTime.UtcNow - f.LastWriteTimeUtc < Forget).Select(Key).OfType<PictureKey>().Where(k => !Has(tenantId, k)).ToList();

    public IReadOnlyList<Guid> Tenants() => !Directory.Exists(_root) ? []
        : Directory.EnumerateDirectories(_root).Select(d => Guid.TryParseExact(Path.GetFileName(d), "N", out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToList();

    public IReadOnlyList<(PictureKey Picture, DateTimeOffset Since)> List(Guid tenantId) =>
        Files(tenantId, Picture).Select(f => (Key: Key(f), f.LastWriteTimeUtc)).Where(f => f.Key is not null)
            .Select(f => (f.Key!, new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero))).ToList();

    public void Remove(Guid tenantId, PictureKey picture) => File.Delete(At(tenantId, picture, Picture));

    public void Tidy(Guid tenantId)
    {
        foreach (var file in Files(tenantId, Question).Concat(Files(tenantId, Part)).Where(f => DateTime.UtcNow - f.LastWriteTimeUtc >= Forget).ToList())
        {
            file.Delete();
        }
    }

    private string Folder(Guid tenantId) => Path.Combine(_root, tenantId.ToString("N"));

    private string At(Guid tenantId, PictureKey picture, string kind)
    {
        ArgumentNullException.ThrowIfNull(picture);
        return ProductPictures.IsHash(picture.Hash)
            ? Path.Combine(Folder(tenantId), string.Create(CultureInfo.InvariantCulture, $"{picture.ProductId:N}.{picture.Hash}{kind}"))
            : throw new ArgumentException("Not a picture's hash.", nameof(picture));
    }

    private IEnumerable<FileInfo> Files(Guid tenantId, string kind) =>
        new DirectoryInfo(Folder(tenantId)) is { Exists: true } folder ? folder.EnumerateFiles("*" + kind) : [];

    private static PictureKey? Key(FileInfo file) =>
        file.Name.Split('.') is [var product, var hash, _] && Guid.TryParseExact(product, "N", out var id) && ProductPictures.IsHash(hash) ? new PictureKey(id, hash) : null;
}
