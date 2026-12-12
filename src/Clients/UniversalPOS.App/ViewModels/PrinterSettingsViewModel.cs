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

/// <summary>This device's receipt printer: preview only or a network ESC/POS printer, paper width and cash drawer (settings.edit).</summary>
public sealed partial class PrinterSettingsViewModel(CommandRunner runner, IPrinterSettingsStore store, IReceiptPrinterService printer)
    : PageViewModel(runner)
{
    public ObservableCollection<string> Kinds { get; } = ["Show on screen only", "Network printer (LAN)"];

    public ObservableCollection<string> Widths { get; } = ["80 mm (48 characters)", "58 mm (32 characters)"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNetwork))]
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
        SelectedKind = Kinds[s.Kind == PrinterKind.Network ? 1 : 0];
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

        return new PrinterSettings(IsNetwork ? PrinterKind.Network : PrinterKind.PreviewOnly, host, port,
            SelectedWidth == Widths[1] ? PaperWidth.Mm58 : PaperWidth.Mm80, OpenDrawer);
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
            InfoMessage = "Saved.";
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

        if (settings.Kind != PrinterKind.Network)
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
            InfoMessage = "Test page sent.";
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            ErrorMessage = $"Could not reach the printer: {ex.Message}";
        }
    }
}
