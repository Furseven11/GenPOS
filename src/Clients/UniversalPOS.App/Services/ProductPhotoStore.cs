using GraphicsImage = Microsoft.Maui.Graphics.IImage;
using ImageFormat = Microsoft.Maui.Graphics.ImageFormat;

namespace UniversalPOS.App.Services;

/// <summary>Product photos in the app's data folder (photos/), resized to fit 256×256 and saved as JPEG.</summary>
public interface IProductPhotoStore
{
    /// <summary>True when this device can take a photo with its camera.</summary>
    bool CanTakePhoto { get; }

    /// <summary>Lets the user choose a picture file; returns the saved file name, or null when cancelled.</summary>
    Task<string?> PickAndSaveAsync(CancellationToken cancellationToken = default);

    /// <summary>Opens the camera; returns the saved file name, or null when cancelled.</summary>
    Task<string?> TakeAndSaveAsync(CancellationToken cancellationToken = default);

    /// <summary>Full path of a saved photo, or null when there is none or the file is missing.</summary>
    string? PathFor(string? fileName);
}

public sealed class ProductPhotoStore : IProductPhotoStore
{
    public const int Size = 256;
    private const long MaxBytes = 15 * 1024 * 1024;

    private static string Folder => Path.Combine(FileSystem.AppDataDirectory, "photos");

    public bool CanTakePhoto => MediaPicker.Default.IsCaptureSupported;

    public async Task<string?> PickAndSaveAsync(CancellationToken cancellationToken = default)
    {
        var file = await MainThread.InvokeOnMainThreadAsync(() =>
            FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose a product photo", FileTypes = FilePickerFileType.Images }));
        return await SaveAsync(file, cancellationToken);
    }

    public async Task<string?> TakeAndSaveAsync(CancellationToken cancellationToken = default)
    {
        if (!MediaPicker.Default.IsCaptureSupported)
        {
            throw new UniversalPOS.Application.Common.ValidationException("This device has no camera for photos. Choose a picture file instead.");
        }

        var status = await MainThread.InvokeOnMainThreadAsync(Microsoft.Maui.ApplicationModel.Permissions.RequestAsync<Microsoft.Maui.ApplicationModel.Permissions.Camera>);
        if (status != PermissionStatus.Granted)
        {
            throw new UniversalPOS.Application.Common.ValidationException("Camera permission was not given. Allow it in the device settings, or choose a picture file.");
        }

        var file = await MainThread.InvokeOnMainThreadAsync(() =>
            MediaPicker.Default.CapturePhotoAsync(new MediaPickerOptions { Title = "Product photo" }));
        return await SaveAsync(file, cancellationToken);
    }

    private static async Task<string?> SaveAsync(FileResult? file, CancellationToken cancellationToken)
    {
        if (file is null)
        {
            return null;
        }

        await using var input = await file.OpenReadAsync();
        if (input.CanSeek && input.Length > MaxBytes)
        {
            throw new UniversalPOS.Application.Common.ValidationException("The picture is larger than 15 MB.");
        }

        using var buffer = new MemoryStream();
        await input.CopyToAsync(buffer, cancellationToken);
        Directory.CreateDirectory(Folder);
        var name = $"{Guid.CreateVersion7():N}.jpg";
        var bytes = Resize(buffer.ToArray()) ?? buffer.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(Folder, name), bytes, cancellationToken);
        return name;
    }

    public string? PathFor(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(['/', '\\']) >= 0)
        {
            return null;
        }

        var path = Path.Combine(Folder, fileName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Downsizes to fit 256×256 as JPEG; null if the platform can't decode it (the original is kept then).</summary>
    private static byte[]? Resize(byte[] original)
    {
        try
        {
            using var source = new MemoryStream(original);
#if ANDROID || WINDOWS
            GraphicsImage? image = new Microsoft.Maui.Graphics.Platform.PlatformImageLoadingService().FromStream(source);
#else
            GraphicsImage? image = null;
#endif
            if (image is null)
            {
                return null;
            }

            using var small = image.Width > Size || image.Height > Size ? image.Downsize(Size, disposeOriginal: true) : image;
            using var output = new MemoryStream();
            small.Save(output, ImageFormat.Jpeg, 0.85f);
            return output.ToArray();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }
}
