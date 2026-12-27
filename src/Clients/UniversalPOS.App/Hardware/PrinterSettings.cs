using UniversalPOS.Application.Abstractions.Hardware;

namespace UniversalPOS.App.Hardware;

public enum PrinterKind
{
    /// <summary>Nothing printed; the receipt shows on screen only.</summary>
    PreviewOnly = 0,

    /// <summary>A thermal printer on the store network (ESC/POS over TCP, usually port 9100).</summary>
    Network = 1,

    /// <summary>A paired Bluetooth thermal printer (ESC/POS over the Bluetooth serial profile).</summary>
    Bluetooth = 2,

    /// <summary>A printer installed on this PC, such as a USB receipt printer (ESC/POS through the Windows spooler).</summary>
    PcPrinter = 3,
}

/// <summary>This device's printer set-up (device setting, not synced).</summary>
/// <param name="BluetoothAddress">The paired printer's address (Android) or device id (Windows).</param>
/// <param name="PcPrinterName">The printer's name in Windows.</param>
public sealed record PrinterSettings(PrinterKind Kind, string? Host, int Port, PaperWidth PaperWidth, bool OpenDrawerOnCash,
    string? BluetoothAddress = null, string? BluetoothName = null,
    UniversalPOS.Application.Catalog.LabelCodeStyle LabelStyle = UniversalPOS.Application.Catalog.LabelCodeStyle.Barcode,
    string? PcPrinterName = null)
{
    public const int DefaultPort = 9100;

    public static PrinterSettings Default { get; } = new(PrinterKind.PreviewOnly, null, DefaultPort, PaperWidth.Mm80, false);

    /// <summary>True when receipts actually go to a printer.</summary>
    public bool CanPrint => Kind switch
    {
        PrinterKind.Network => !string.IsNullOrWhiteSpace(Host),
        PrinterKind.Bluetooth => !string.IsNullOrWhiteSpace(BluetoothAddress),
        PrinterKind.PcPrinter => !string.IsNullOrWhiteSpace(PcPrinterName),
        _ => false,
    };
}

public interface IPrinterSettingsStore
{
    PrinterSettings Get();

    void Save(PrinterSettings settings);
}

/// <summary>Kept in MAUI Preferences: device-local, not personal data, survives app updates.</summary>
public sealed class PreferencesPrinterSettingsStore : IPrinterSettingsStore
{
    private const string Prefix = "printer.";

    public PrinterSettings Get() => new(
        (PrinterKind)Preferences.Default.Get(Prefix + "kind", (int)PrinterKind.PreviewOnly),
        Preferences.Default.Get<string?>(Prefix + "host", null),
        Preferences.Default.Get(Prefix + "port", PrinterSettings.DefaultPort),
        Preferences.Default.Get(Prefix + "width", 80) == 58 ? PaperWidth.Mm58 : PaperWidth.Mm80,
        Preferences.Default.Get(Prefix + "drawer", false),
        Preferences.Default.Get<string?>(Prefix + "bt.address", null),
        Preferences.Default.Get<string?>(Prefix + "bt.name", null),
        (UniversalPOS.Application.Catalog.LabelCodeStyle)Preferences.Default.Get(Prefix + "label.style", 0),
        Preferences.Default.Get<string?>(Prefix + "pc.name", null));

    public void Save(PrinterSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Preferences.Default.Set(Prefix + "kind", (int)settings.Kind);
        Preferences.Default.Set(Prefix + "host", settings.Host);
        Preferences.Default.Set(Prefix + "port", settings.Port);
        Preferences.Default.Set(Prefix + "width", (int)settings.PaperWidth);
        Preferences.Default.Set(Prefix + "drawer", settings.OpenDrawerOnCash);
        Preferences.Default.Set(Prefix + "bt.address", settings.BluetoothAddress);
        Preferences.Default.Set(Prefix + "bt.name", settings.BluetoothName);
        Preferences.Default.Set(Prefix + "label.style", (int)settings.LabelStyle);
        Preferences.Default.Set(Prefix + "pc.name", settings.PcPrinterName);
    }
}
