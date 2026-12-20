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
/// This device's receipt printer: preview only, a network (LAN/Wi-Fi) or a paired Bluetooth ESC/POS printer, paper width
/// and cash drawer (settings.edit).
/// </summary>
public sealed partial class PrinterSettingsViewModel(CommandRunner runner, IPrinterSettingsStore store, IReceiptPrinterService printer,
    IBluetoothPrinterLink bluetooth)
    : PageViewModel(runner)
{
    public ObservableCollection<string> Kinds { get; } = ["Show on screen only", "Network printer (LAN or Wi-Fi)", "Bluetooth printer"];

    public ObservableCollection<BluetoothPrinterInfo> PairedPrinters { get; } = [];

    [ObservableProperty]
    public partial BluetoothPrinterInfo? SelectedBluetooth { get; set; }

    public bool IsBluetooth => SelectedKind == Kinds[2];

    public bool HasDrawerOption => IsNetwork || IsBluetooth;

    public ObservableCollection<string> Widths { get; } = ["80 mm (48 characters)", "58 mm (32 characters)"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNetwork))]
    [NotifyPropertyChangedFor(nameof(IsBluetooth))]
    [NotifyPropertyChangedFor(nameof(HasDrawerOption))]
    public partial string? SelectedKind { get; set; }

    public bool IsNetwork => SelectedKind == Kinds[1];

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
        SelectedKind = Kinds[s.Kind switch { PrinterKind.Network => 1, PrinterKind.Bluetooth => 2, _ => 0 }];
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

        var kind = IsNetwork ? PrinterKind.Network : IsBluetooth ? PrinterKind.Bluetooth : PrinterKind.PreviewOnly;
        return new PrinterSettings(kind, host, port, SelectedWidth == Widths[1] ? PaperWidth.Mm58 : PaperWidth.Mm80, OpenDrawer,
            SelectedBluetooth?.Address, SelectedBluetooth?.Name, store.Get().LabelStyle);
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
