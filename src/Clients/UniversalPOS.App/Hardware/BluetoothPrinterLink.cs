namespace UniversalPOS.App.Hardware;

/// <summary>A Bluetooth printer the device is paired with.</summary>
/// <param name="Address">Android: the MAC address. Windows: the RFCOMM service's device id.</param>
public sealed record BluetoothPrinterInfo(string Name, string Address);

/// <summary>
/// Sends raw ESC/POS bytes to a paired Bluetooth thermal printer over the serial port profile (SPP / RFCOMM). Pairing
/// itself is done in the system's Bluetooth settings. Platform implementations live under Platforms/.
/// </summary>
public interface IBluetoothPrinterLink
{
    bool IsSupported { get; }

    Task<IReadOnlyList<BluetoothPrinterInfo>> ListPairedAsync(CancellationToken cancellationToken = default);

    Task SendAsync(string address, byte[] data, CancellationToken cancellationToken = default);
}

/// <summary>Used where the platform has no Bluetooth support.</summary>
public sealed class UnsupportedBluetoothPrinterLink : IBluetoothPrinterLink
{
    public bool IsSupported => false;

    public Task<IReadOnlyList<BluetoothPrinterInfo>> ListPairedAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BluetoothPrinterInfo>>([]);

    public Task SendAsync(string address, byte[] data, CancellationToken cancellationToken = default) =>
        throw new IOException("Bluetooth printing is not available on this device.");
}
