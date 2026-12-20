using UniversalPOS.Application.Abstractions.Hardware;

namespace UniversalPOS.App.Hardware;

/// <summary>
/// Scanner that "types" into the focused field and presses Enter (Z108 keyboard mode or a USB HID scanner).
/// The UI forwards the completed text to <see cref="Submit"/>.
/// </summary>
public sealed class KeyboardWedgeScanner : IBarcodeScannerService
{
    public event EventHandler<BarcodeScannedEventArgs>? BarcodeScanned;

    public bool IsRunning { get; private set; }

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        IsRunning = true;
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        IsRunning = false;
        return Task.CompletedTask;
    }

    public void Submit(string? text)
    {
        var code = text?.Trim();
        if (!string.IsNullOrEmpty(code))
        {
            BarcodeScanned?.Invoke(this, new BarcodeScannedEventArgs(code, null, ScanSource.KeyboardWedge));
        }
    }
}
