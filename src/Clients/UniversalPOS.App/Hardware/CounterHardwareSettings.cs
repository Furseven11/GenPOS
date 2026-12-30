using UniversalPOS.App.ViewModels;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.App.Hardware;

/// <summary>What this counter keeps in Preferences and the owner can also change on the portal (docs/SPRINT-40.md).</summary>
public sealed class CounterHardwareSettings(IPrinterSettingsStore printers, IAutoSignInSettings autoSignIn) : ICounterHardwareSettings
{
    public int AutoSignInMilliseconds
    {
        get => (int)autoSignIn.Delay.TotalMilliseconds;
        set => autoSignIn.Delay = TimeSpan.FromMilliseconds(value);
    }

    public CounterPrinter GetPrinter()
    {
        var p = printers.Get();
        var (connection, name) = p.Kind switch
        {
            PrinterKind.Network => (CounterPrinterConnection.Network, null),
            PrinterKind.Bluetooth => (CounterPrinterConnection.Bluetooth, p.BluetoothName),
            PrinterKind.PcPrinter => (CounterPrinterConnection.ThisPc, p.PcPrinterName),
            _ => (CounterPrinterConnection.ScreenOnly, (string?)null),
        };
        return new CounterPrinter(connection, p.Host, p.Port, name, (int)p.PaperWidth, p.OpenDrawerOnCash);
    }

    public void SavePrinter(CounterPrinter printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        var now = printers.Get();
        printers.Save(now with
        {
            // Bluetooth and USB are only sent back to the counter that chose them, so which one it is stays as it is here.
            Kind = printer.Connection switch
            {
                CounterPrinterConnection.Network => PrinterKind.Network,
                CounterPrinterConnection.Bluetooth => PrinterKind.Bluetooth,
                CounterPrinterConnection.ThisPc => PrinterKind.PcPrinter,
                _ => PrinterKind.PreviewOnly,
            },
            Host = printer.Host,
            Port = printer.Port,
            PaperWidth = printer.Paper == 58 ? PaperWidth.Mm58 : PaperWidth.Mm80,
            OpenDrawerOnCash = printer.OpenDrawer,
        });
    }
}
