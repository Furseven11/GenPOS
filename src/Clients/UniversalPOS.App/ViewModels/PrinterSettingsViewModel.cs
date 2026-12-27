using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Identity;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// This device's receipt printer: preview only, a printer installed on this PC (USB), a network (LAN/Wi-Fi) or a paired
/// Bluetooth ESC/POS printer, paper width and cash drawer (settings.edit).
/// </summary>
public sealed partial class PrinterSettingsViewModel(CommandRunner runner, IPrinterSettingsStore store, IReceiptPrinterService printer,
    IBluetoothPrinterLink bluetooth, IPcPrinterLink pcPrinters)
    : PageViewModel(runner)
{
    private const string ScreenOnly = "Show on screen only";
    private const string PcPrinter = "Printer connected to this PC (USB)";
    private const string NetworkPrinter = "Network printer (LAN or Wi-Fi)";
    private const string BluetoothPrinter = "Bluetooth printer";

    public ObservableCollection<string> Kinds { get; } = pcPrinters.IsSupported
        ? [ScreenOnly, PcPrinter, NetworkPrinter, BluetoothPrinter]
        : [ScreenOnly, NetworkPrinter, BluetoothPrinter];

    public string Introduction { get; } = pcPrinters.IsSupported
        ? "Settings for this device only. Works with ESC/POS thermal printers: USB printers installed on this PC, network (LAN or Wi-Fi) and Bluetooth."
        : "Settings for this device only. Network (LAN or Wi-Fi) and Bluetooth ESC/POS thermal printers are supported. The Z108's built-in printer will be added when the ZCS SDK arrives.";

    public ObservableCollection<PcPrinterInfo> InstalledPrinters { get; } = [];

    [ObservableProperty]
    public partial PcPrinterInfo? SelectedPcPrinter { get; set; }

    public bool IsPcPrinter => SelectedKind == PcPrinter;

    public ObservableCollection<BluetoothPrinterInfo> PairedPrinters { get; } = [];

    [ObservableProperty]
    public partial BluetoothPrinterInfo? SelectedBluetooth { get; set; }

    public bool IsBluetooth => SelectedKind == BluetoothPrinter;

    public bool HasDrawerOption => IsNetwork || IsBluetooth || IsPcPrinter;

    public ObservableCollection<string> Widths { get; } = ["80 mm (48 characters)", "58 mm (32 characters)"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNetwork))]
    [NotifyPropertyChangedFor(nameof(IsBluetooth))]
    [NotifyPropertyChangedFor(nameof(IsPcPrinter))]
    [NotifyPropertyChangedFor(nameof(HasDrawerOption))]
    public partial string? SelectedKind { get; set; }

    public bool IsNetwork => SelectedKind == NetworkPrinter;

    /// <summary>The PC's printers are listed as soon as that kind is chosen.</summary>
    partial void OnSelectedKindChanged(string? value)
    {
        if (value == PcPrinter)
        {
            FindInstalledCommand.Execute(null);
        }
    }

    [ObservableProperty]
    public partial string Host { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Port { get; set; } = PrinterSettings.DefaultPort.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [ObservableProperty]
    public partial string? SelectedWidth { get; set; }

    [ObservableProperty]
    public partial bool OpenDrawer { get; set; }

    public void Load()
    {
        var s = store.Get();
        InstalledPrinters.Clear();
        if (s.PcPrinterName is { } name)
        {
            var saved = new PcPrinterInfo(name, false, false);
            InstalledPrinters.Add(saved);
            SelectedPcPrinter = saved;
        }

        SelectedKind = s.Kind switch
        {
            PrinterKind.Network => NetworkPrinter,
            PrinterKind.Bluetooth => BluetoothPrinter,
            PrinterKind.PcPrinter => PcPrinter,
            _ => ScreenOnly,
        };
        PairedPrinters.Clear();
        if (s.BluetoothAddress is { } address)
        {
            var saved = new BluetoothPrinterInfo(s.BluetoothName ?? address, address);
            PairedPrinters.Add(saved);
            SelectedBluetooth = saved;
        }
        Host = s.Host ?? string.Empty;
        Port = s.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        SelectedWidth = Widths[s.PaperWidth == PaperWidth.Mm58 ? 1 : 0];
        OpenDrawer = s.OpenDrawerOnCash;
    }

    private PrinterSettings? Read()
    {
        if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
        {
            ErrorMessage = "Enter the port, usually 9100.";
            return null;
        }

        var host = string.IsNullOrWhiteSpace(Host) ? null : Host.Trim();
        if (IsNetwork && host is null)
        {
            ErrorMessage = "Enter the printer's IP address, e.g. 192.168.1.50.";
            return null;
        }

        if (IsBluetooth && SelectedBluetooth is null)
        {
            ErrorMessage = "Tap \"Find paired printers\" and choose the printer. Pair it first in the system's Bluetooth settings.";
            return null;
        }

        if (IsPcPrinter && SelectedPcPrinter is null)
        {
            ErrorMessage = "Choose the receipt printer from the list.";
            return null;
        }

        var kind = IsNetwork ? PrinterKind.Network
            : IsBluetooth ? PrinterKind.Bluetooth
            : IsPcPrinter ? PrinterKind.PcPrinter
            : PrinterKind.PreviewOnly;
        return new PrinterSettings(kind, host, port, SelectedWidth == Widths[1] ? PaperWidth.Mm58 : PaperWidth.Mm80, OpenDrawer,
            SelectedBluetooth?.Address, SelectedBluetooth?.Name, store.Get().LabelStyle,
            SelectedPcPrinter?.Name);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var settings = Read();
        if (settings is null)
        {
            return;
        }

        // Device setting: the permission is checked by the Application layer before saving.
        if (await RunAsync(async (sp, approvalId) =>
            {
                await sp.GetRequiredService<IAuthorizationService>().EnsureAsync(Permissions.SettingsEdit, approvalId);
            }))
        {
            store.Save(settings);
            Notify.Show(NoticeKind.Success, "Saved.");
        }
    }

    [RelayCommand]
    private async Task TestAsync()
    {
        var settings = Read();
        if (settings is null)
        {
            return;
        }

        if (!settings.CanPrint)
        {
            InfoMessage = "Receipts show on screen only; nothing to test.";
            return;
        }

        await SaveAsync();
        if (HasError)
        {
            return;
        }

        try
        {
            await printer.PrintTestPageAsync();
            Notify.Show(NoticeKind.Success, "Test page sent.");
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            ErrorMessage = $"Could not reach the printer: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task FindInstalledAsync()
    {
        ErrorMessage = null;
        InfoMessage = null;
        try
        {
            var found = await pcPrinters.ListAsync();
            var current = SelectedPcPrinter?.Name;
            InstalledPrinters.Clear();
            foreach (var p in found)
            {
                InstalledPrinters.Add(p);
            }

            // Not chosen for the user when there are several: an office printer would print pages of codes.
            SelectedPcPrinter = InstalledPrinters.FirstOrDefault(p => p.Name == current) ?? (found.Count == 1 ? found[0] : null);
            if (found.Count == 0)
            {
                ErrorMessage = "Windows has no printer installed. Connect the printer, install its driver so that it shows in Windows under Printers & scanners, then tap \"Refresh the list\".";
            }
            else if (current is not null && SelectedPcPrinter?.Name != current)
            {
                ErrorMessage = $"\"{current}\" is no longer installed on this PC. Choose the printer again.";
            }
        }
        catch (IOException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task FindPairedAsync()
    {
        ErrorMessage = null;
        InfoMessage = null;
        if (!bluetooth.IsSupported)
        {
            ErrorMessage = "This device has no Bluetooth.";
            return;
        }

        try
        {
            var found = await bluetooth.ListPairedAsync();
            var current = SelectedBluetooth?.Address;
            PairedPrinters.Clear();
            foreach (var p in found)
            {
                PairedPrinters.Add(p);
            }

            SelectedBluetooth = PairedPrinters.FirstOrDefault(p => p.Address == current) ?? PairedPrinters.FirstOrDefault();
            InfoMessage = found.Count == 0
                ? "No paired Bluetooth devices. Turn the printer on and pair it in the system's Bluetooth settings, then try again."
                : $"{found.Count} paired device(s). Choose the printer, then print a test page.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ErrorMessage = ex.Message;
        }
    }
}
