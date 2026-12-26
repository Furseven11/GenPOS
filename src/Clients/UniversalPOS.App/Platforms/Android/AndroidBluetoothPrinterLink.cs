using Android.Bluetooth;
using UniversalPOS.App.Hardware;

namespace UniversalPOS.App.Platforms;

/// <summary>
/// Classic Bluetooth (SPP) printing on Android: most 58/80 mm Bluetooth thermal printers. The printer is paired first in
/// Android's Bluetooth settings. Android 12+ asks the user once for the "Nearby devices" permission.
/// </summary>
public sealed class AndroidBluetoothPrinterLink : IBluetoothPrinterLink
{
    private static readonly Java.Util.UUID SerialPortProfile = Java.Util.UUID.FromString("00001101-0000-1000-8000-00805F9B34FB")!;

    public bool IsSupported => Adapter is not null;

    private static BluetoothAdapter? Adapter =>
        (Android.App.Application.Context.GetSystemService(Android.Content.Context.BluetoothService) as BluetoothManager)?.Adapter;

    public async Task<IReadOnlyList<BluetoothPrinterInfo>> ListPairedAsync(CancellationToken cancellationToken = default)
    {
        var adapter = await ReadyAdapterAsync();
        return adapter.BondedDevices?
            .Where(d => d.Address is not null)
            .Select(d => new BluetoothPrinterInfo(string.IsNullOrWhiteSpace(d.Name) ? d.Address! : d.Name!, d.Address!))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];
    }

    public async Task SendAsync(string address, byte[] data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        var adapter = await ReadyAdapterAsync();
        var device = adapter.GetRemoteDevice(address) ?? throw new IOException("The Bluetooth printer was not found. Pair it again.");
        await Task.Run(async () =>
        {
            using var socket = device.CreateRfcommSocketToServiceRecord(SerialPortProfile)
                               ?? throw new IOException("Could not open a connection to the Bluetooth printer.");
            try
            {
                socket.Connect();
                var output = socket.OutputStream ?? throw new IOException("The Bluetooth printer did not accept data.");
                await output.WriteAsync(data, cancellationToken);
                await output.FlushAsync(cancellationToken);

                // Give the printer time to take the data before the link closes; cheap printers drop the tail otherwise.
                await Task.Delay(400 + (data.Length / 20), cancellationToken);
            }
            catch (Java.IO.IOException ex)
            {
                throw new IOException($"Could not reach the Bluetooth printer. Check it is on and in range. ({ex.Message})", ex);
            }
            finally
            {
                socket.Close();
            }
        }, cancellationToken);
    }

    private static async Task<BluetoothAdapter> ReadyAdapterAsync()
    {
        var adapter = Adapter ?? throw new IOException("This device has no Bluetooth.");
        var status = await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var current = await Microsoft.Maui.ApplicationModel.Permissions.CheckStatusAsync<BluetoothConnectPermission>();
            return current == PermissionStatus.Granted
                ? current
                : await Microsoft.Maui.ApplicationModel.Permissions.RequestAsync<BluetoothConnectPermission>();
        });
        if (status != PermissionStatus.Granted)
        {
            throw new IOException($"Allow \"Nearby devices\" for {UniversalPOS.App.Services.AppEdition.ProductName} in Android settings to use a Bluetooth printer.");
        }

        if (!adapter.IsEnabled)
        {
            throw new IOException("Turn on Bluetooth first.");
        }

        return adapter;
    }

    /// <summary>BLUETOOTH_CONNECT on Android 12+; the old install-time BLUETOOTH permission before that. No location.</summary>
    private sealed class BluetoothConnectPermission : Microsoft.Maui.ApplicationModel.Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            OperatingSystem.IsAndroidVersionAtLeast(31)
                ? [(Android.Manifest.Permission.BluetoothConnect, true)]
                : [(Android.Manifest.Permission.Bluetooth, false)];
    }
}
