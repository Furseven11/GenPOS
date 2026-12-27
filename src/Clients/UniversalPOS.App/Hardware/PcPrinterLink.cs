namespace UniversalPOS.App.Hardware;

/// <summary>A printer installed on this PC, as listed in Windows under Printers &amp; scanners.</summary>
/// <param name="Name">The name Windows gives it; also how it is found again.</param>
/// <param name="IsUsb">Connected to this PC with a USB cable.</param>
/// <param name="IsOffline">Windows says it is off or unplugged.</param>
public sealed record PcPrinterInfo(string Name, bool IsUsb, bool IsOffline)
{
    public string Label => (IsUsb, IsOffline) switch
    {
        (true, true) => $"{Name} (USB, offline)",
        (true, false) => $"{Name} (USB)",
        (false, true) => $"{Name} (offline)",
        _ => Name,
    };
}

/// <summary>
/// Sends raw ESC/POS bytes to a printer installed on this PC: USB receipt printers, and any other printer Windows has a
/// driver for. Windows only; Android has no such list.
/// </summary>
public interface IPcPrinterLink
{
    bool IsSupported { get; }

    /// <summary>The installed printers, USB ones first. Leaves out those that only make files (PDF, XPS, OneNote, fax).</summary>
    Task<IReadOnlyList<PcPrinterInfo>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Prints, or throws <see cref="IOException"/> with a reason for the cashier. What failed is not printed later.</summary>
    Task SendAsync(string printerName, byte[] data, CancellationToken cancellationToken = default);
}

/// <summary>Used where the platform has no list of installed printers.</summary>
public sealed class UnsupportedPcPrinterLink : IPcPrinterLink
{
    public bool IsSupported => false;

    public Task<IReadOnlyList<PcPrinterInfo>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PcPrinterInfo>>([]);

    public Task SendAsync(string printerName, byte[] data, CancellationToken cancellationToken = default) =>
        throw new IOException("This device has no installed printers. Choose a network or Bluetooth printer.");
}
