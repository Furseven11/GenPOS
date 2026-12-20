using DevicePlatform = UniversalPOS.Domain.Devices.DevicePlatform;
using MauiDevicePlatform = Microsoft.Maui.Devices.DevicePlatform;

namespace UniversalPOS.App.Services.Ui;

/// <summary>Shell navigation and alerts, always on the UI thread.</summary>
public sealed class ShellNavigator : INavigator
{
    public Task GoToAsync(string route, IDictionary<string, object>? parameters = null) =>
        MainThread.InvokeOnMainThreadAsync(() => parameters is null
            ? Shell.Current.GoToAsync(route)
            : Shell.Current.GoToAsync(route, parameters));

    public Task BackAsync() => MainThread.InvokeOnMainThreadAsync(() => Shell.Current.GoToAsync(".."));

    public Task<bool> ConfirmAsync(string title, string message, string accept = "Yes", string cancel = "No") =>
        MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayAlertAsync(title, message, accept, cancel));

    public Task AlertAsync(string title, string message) =>
        MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayAlertAsync(title, message, "OK"));

    public Task<string?> PromptAsync(string title, string message, string accept = "OK", int maxLength = 200) =>
        MainThread.InvokeOnMainThreadAsync<string?>(async () =>
            await Shell.Current.DisplayPromptAsync(title, message, accept, "Cancel", maxLength: maxLength));

    public Task<string?> ChooseAsync(string title, IReadOnlyList<string> options) =>
        MainThread.InvokeOnMainThreadAsync<string?>(async () =>
        {
            var choice = await Shell.Current.DisplayActionSheetAsync(title, "Cancel", null, [.. options]);
            return choice is null || choice == "Cancel" || !options.Contains(choice) ? null : choice;
        });
}

public sealed class MainThreadDispatcher : IUiDispatcher
{
    public void Post(Action action) => MainThread.BeginInvokeOnMainThread(action);
}

public sealed class MauiAppEnvironment : IAppEnvironment
{
    public string DeviceName => DeviceInfo.Current.Name is { Length: > 0 } name ? name : DeviceInfo.Current.Model;

    public DevicePlatform Platform => DeviceInfo.Current.Platform == MauiDevicePlatform.WinUI
        ? DevicePlatform.Windows
        : DevicePlatform.Android;

    public string AppVersion => AppInfo.Current.VersionString;

    public string DisplayVersion => Display(AppVersion);

    internal static string Display(string version)
    {
        var parts = version.Split('.');
        return parts.Length == 4 && parts[3] == "0" ? string.Join('.', parts[..3]) : version;
    }
}

/// <summary>CSV files through the system file picker and the toolkit's file saver.</summary>
public sealed class MauiFileExchange : IFileExchange
{
    /// <summary>Largest file read for import (a 50,000-row catalog is well under this).</summary>
    private const long MaxBytes = 20 * 1024 * 1024;

    private static readonly FilePickerFileType CsvTypes = new(new Dictionary<Microsoft.Maui.Devices.DevicePlatform, IEnumerable<string>>
    {
        [Microsoft.Maui.Devices.DevicePlatform.Android] = ["text/csv", "text/comma-separated-values", "text/plain", "application/vnd.ms-excel"],
        [Microsoft.Maui.Devices.DevicePlatform.WinUI] = [".csv", ".txt"],
    });

    public async Task<(string FileName, string Text)?> PickTextFileAsync(CancellationToken cancellationToken = default)
    {
        var file = await MainThread.InvokeOnMainThreadAsync(() =>
            FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose a CSV file", FileTypes = CsvTypes }));
        if (file is null)
        {
            return null;
        }

        await using var stream = await file.OpenReadAsync();
        if (stream.CanSeek && stream.Length > MaxBytes)
        {
            throw new UniversalPOS.Application.Common.ValidationException("The file is larger than 20 MB.");
        }

        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return (file.FileName, await reader.ReadToEndAsync(cancellationToken));
    }

    public async Task<PickedFile?> PickFileAsync(string title, CancellationToken cancellationToken = default)
    {
        var file = await MainThread.InvokeOnMainThreadAsync(() => FilePicker.Default.PickAsync(new PickOptions { PickerTitle = title }));
        return file is null ? null : new PickedFile(file.FileName, file.OpenReadAsync);
    }

    public async Task<string?> SaveTextFileAsync(string suggestedName, string text, CancellationToken cancellationToken = default)
    {
        using var stream = new MemoryStream(new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text));
        return await SaveFileAsync(suggestedName, stream, cancellationToken);
    }

    public async Task<string?> SaveFileAsync(string suggestedName, Stream stream, CancellationToken cancellationToken = default)
    {
        var result = await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync(suggestedName, stream, cancellationToken);
        if (result.IsSuccessful)
        {
            return result.FilePath;
        }

        // Cancelling the save dialog is reported as a failure too; treat it as "no file".
        var cancelled = result.Exception is null or OperationCanceledException
                        || result.Exception.Message.Contains("cancel", StringComparison.OrdinalIgnoreCase);
        return cancelled ? null : throw result.Exception!;
    }
}
