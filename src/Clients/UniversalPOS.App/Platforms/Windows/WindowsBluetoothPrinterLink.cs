using UniversalPOS.App.Hardware;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace UniversalPOS.App.Platforms;

/// <summary>
/// Bluetooth printing on Windows through the paired printer's serial port service (RFCOMM). Pair the printer first in
/// Windows Settings › Bluetooth &amp; devices.
/// </summary>
public sealed class WindowsBluetoothPrinterLink : IBluetoothPrinterLink
{
    public bool IsSupported => true;

    public async Task<IReadOnlyList<BluetoothPrinterInfo>> ListPairedAsync(CancellationToken cancellationToken = default)
    {
        var selector = RfcommDeviceService.GetDeviceSelector(RfcommServiceId.SerialPort);
        var found = await DeviceInformation.FindAllAsync(selector).AsTask(cancellationToken);
        return found.Select(d => new BluetoothPrinterInfo(string.IsNullOrWhiteSpace(d.Name) ? d.Id : d.Name, d.Id))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task SendAsync(string address, byte[] data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var service = await RfcommDeviceService.FromIdAsync(address).AsTask(timeout.Token)
                                ?? throw new IOException("The Bluetooth printer was not found. Pair it again in Windows settings.");
            using var socket = new StreamSocket();
            await socket.ConnectAsync(service.ConnectionHostName, service.ConnectionServiceName).AsTask(timeout.Token);
            using var writer = new DataWriter(socket.OutputStream);
            writer.WriteBytes(data);
            await writer.StoreAsync().AsTask(timeout.Token);
            await writer.FlushAsync().AsTask(timeout.Token);
            writer.DetachStream();
            await Task.Delay(400 + (data.Length / 20), timeout.Token);
        }
        catch (Exception ex) when (ex is not IOException and not OperationCanceledException)
        {
            throw new IOException($"Could not reach the Bluetooth printer. Check it is on and in range. ({ex.Message})", ex);
        }
    }
}
