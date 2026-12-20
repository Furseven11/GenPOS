namespace UniversalPOS.Application.Abstractions.Hardware;

public interface IBarcodeScannerService
{
    event EventHandler<BarcodeScannedEventArgs>? BarcodeScanned;

    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task StopAsync();
}

public enum ScanSource
{
    KeyboardWedge = 1,
    BroadcastIntent = 2,
    Camera = 3,
    VendorSdk = 4,
}

public sealed class BarcodeScannedEventArgs(string code, string? symbology, ScanSource source) : EventArgs
{
    public string Code { get; } = code;

    public string? Symbology { get; } = symbology;

    public ScanSource Source { get; } = source;
}
