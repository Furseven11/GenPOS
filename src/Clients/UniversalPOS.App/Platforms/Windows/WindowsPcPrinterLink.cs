using System.ComponentModel;
using System.Runtime.InteropServices;
using UniversalPOS.App.Hardware;

namespace UniversalPOS.App.Platforms;

/// <summary>
/// Printing through the Windows print spooler (winspool.drv). The bytes go to the printer as they are, past the driver's
/// own page layout, so any ESC/POS receipt printer that shows in Printers &amp; scanners works.
/// </summary>
public sealed class WindowsPcPrinterLink : IPcPrinterLink
{
    private static readonly TimeSpan JobWait = TimeSpan.FromSeconds(5);

    /// <summary>Ports of printers that make a file or a note instead of paper.</summary>
    private static readonly string[] FilePorts = ["PORTPROMPT:", "FILE:", "NUL:", "XPSPORT:", "SHRFAX:"];

    private static readonly string[] FileDrivers = ["Microsoft Print To PDF", "Microsoft XPS", "Send to Microsoft OneNote", "Microsoft Shared Fax"];

    public bool IsSupported => true;

    public Task<IReadOnlyList<PcPrinterInfo>> ListAsync(CancellationToken cancellationToken = default) => Task.Run(List, cancellationToken);

    public Task SendAsync(string printerName, byte[] data, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        ArgumentNullException.ThrowIfNull(data);
        return Task.Run(() => SendCoreAsync(printerName, data, cancellationToken), cancellationToken);
    }

    private static IReadOnlyList<PcPrinterInfo> List()
    {
        const uint localAndConnected = 0x2 | 0x4;
        _ = EnumPrinters(localAndConnected, null, 2, IntPtr.Zero, 0, out var needed, out _);
        if (needed == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            return error == 0 ? [] : throw Failure("Windows could not list the printers.", error);
        }

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!EnumPrinters(localAndConnected, null, 2, buffer, needed, out _, out var count))
            {
                throw Failure("Windows could not list the printers.", Marshal.GetLastPInvokeError());
            }

            var size = Marshal.SizeOf<PrinterInfo2>();
            return Enumerable.Range(0, (int)count)
                .Select(i => Marshal.PtrToStructure<PrinterInfo2>(buffer + (i * size)))
                .Where(p => !string.IsNullOrWhiteSpace(p.PrinterName) && !MakesFiles(p))
                .Select(p => new PcPrinterInfo(p.PrinterName!, p.PortName?.StartsWith("USB", StringComparison.OrdinalIgnoreCase) == true, IsOffline(p)))
                .OrderByDescending(p => p.IsUsb)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool MakesFiles(PrinterInfo2 p) =>
        FilePorts.Contains(p.PortName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
        || FileDrivers.Any(d => p.DriverName?.StartsWith(d, StringComparison.OrdinalIgnoreCase) == true);

    private static bool IsOffline(PrinterInfo2 p) => (p.Attributes & AttributeWorkOffline) != 0 || (p.Status & StatusOffline) != 0;

    private static async Task SendCoreAsync(string printerName, byte[] data, CancellationToken cancellationToken)
    {
        if (!OpenPrinter(printerName, out var printer, IntPtr.Zero))
        {
            throw Failure($"\"{printerName}\" was not found on this PC. Choose the printer again in Printer settings.", Marshal.GetLastPInvokeError());
        }

        try
        {
            // Windows accepts a job for a printer that is off and prints it hours later. Better to say so now.
            if (Problem(printer) is { } problem)
            {
                throw new IOException($"\"{printerName}\" {problem}");
            }

            var job = Write(printer, data);
            await WaitForJobAsync(printer, job, printerName, cancellationToken);
        }
        finally
        {
            _ = ClosePrinter(printer);
        }
    }

    private static string? Problem(IntPtr printer)
    {
        _ = GetPrinter(printer, 2, IntPtr.Zero, 0, out var needed);
        if (needed == 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!GetPrinter(printer, 2, buffer, needed, out _))
            {
                return null; // The status is only a help; printing itself reports what is really wrong.
            }

            var info = Marshal.PtrToStructure<PrinterInfo2>(buffer);
            return IsOffline(info) || (info.Status & StatusNotAvailable) != 0 ? "is off or unplugged. Check its power and USB cable."
                : (info.Status & StatusPaperOut) != 0 ? "is out of paper."
                : (info.Status & StatusDoorOpen) != 0 ? "has its cover open."
                : (info.Status & StatusPaused) != 0 ? "is paused in Windows. Open its print queue and resume it."
                : (info.Status & StatusError) != 0 ? "has an error. Open its print queue in Windows and clear the waiting jobs."
                : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static uint Write(IntPtr printer, byte[] data)
    {
        var document = new DocInfo1 { DocName = "TindahanMate POS", DataType = RawDataType(printer) };
        var job = StartDocPrinter(printer, 1, ref document);
        if (job == 0)
        {
            throw Failure("Windows did not accept the print job.", Marshal.GetLastPInvokeError());
        }

        var error = 0;
        if (!StartPagePrinter(printer))
        {
            error = Marshal.GetLastPInvokeError();
        }
        else
        {
            if (!WritePrinter(printer, data, (uint)data.Length, out var written))
            {
                error = Marshal.GetLastPInvokeError();
            }
            else if (written != data.Length)
            {
                error = ErrorWriteFault;
            }

            _ = EndPagePrinter(printer);
        }

        if (error != 0)
        {
            _ = SetJob(printer, job, 0, IntPtr.Zero, JobControlDelete);
        }

        _ = EndDocPrinter(printer);
        return error == 0 ? job : throw Failure("Windows could not send the print job.", error);
    }

    /// <summary>
    /// Waits until the job has left for the printer. A job that gets stuck is removed, so that a receipt reported as not
    /// printed does not come out later as a second copy.
    /// </summary>
    private static async Task WaitForJobAsync(IntPtr printer, uint job, string printerName, CancellationToken cancellationToken)
    {
        const uint stuck = JobStatusError | JobStatusOffline | JobStatusPaperOut | JobStatusBlocked | JobStatusUserIntervention;
        var until = DateTime.UtcNow + JobWait;
        while (DateTime.UtcNow < until)
        {
            if (JobStatus(printer, job) is not { } status || (status & (JobStatusPrinted | JobStatusComplete)) != 0)
            {
                return;
            }

            if ((status & stuck) != 0)
            {
                _ = SetJob(printer, job, 0, IntPtr.Zero, JobControlDelete);
                throw new IOException((status & JobStatusPaperOut) != 0
                    ? $"\"{printerName}\" is out of paper."
                    : $"\"{printerName}\" did not print. Check its power, USB cable and paper.");
            }

            await Task.Delay(100, cancellationToken);
        }

        // Still printing after the wait, without an error: a long or slow job. It stays with Windows.
    }

    /// <summary>The job's status bits, or null when it is no longer in the queue, which is where printed jobs end.</summary>
    private static uint? JobStatus(IntPtr printer, uint job)
    {
        _ = GetJob(printer, job, 1, IntPtr.Zero, 0, out var needed);
        if (needed == 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            return GetJob(printer, job, 1, buffer, needed, out _) ? Marshal.PtrToStructure<JobInfo1>(buffer).Status : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// "RAW", or "XPS_PASS" for the newer XPS-based drivers, which print nothing when given RAW data
    /// (learn.microsoft.com: "V4 print drivers using RAW mode to send PCL/Postscript directly to the printer").
    /// </summary>
    private static string RawDataType(IntPtr printer)
    {
        const string raw = "RAW";
        _ = GetPrinterDriver(printer, null, 8, IntPtr.Zero, 0, out var needed);
        if (needed == 0)
        {
            return raw;
        }

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            return GetPrinterDriver(printer, null, 8, buffer, needed, out _)
                   && (Marshal.PtrToStructure<DriverInfo8>(buffer).PrinterDriverAttributes & DriverXps) != 0
                ? "XPS_PASS"
                : raw;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IOException Failure(string message, int error) =>
        new($"{message} ({new Win32Exception(error).Message})", new Win32Exception(error));

    private const int ErrorWriteFault = 29;
    private const uint AttributeWorkOffline = 0x400;
    private const uint StatusPaused = 0x1;
    private const uint StatusError = 0x2;
    private const uint StatusPaperOut = 0x10;
    private const uint StatusOffline = 0x80;
    private const uint StatusNotAvailable = 0x1000;
    private const uint StatusDoorOpen = 0x400000;
    private const uint JobStatusError = 0x2;
    private const uint JobStatusOffline = 0x20;
    private const uint JobStatusPaperOut = 0x40;
    private const uint JobStatusPrinted = 0x80;
    private const uint JobStatusBlocked = 0x200;
    private const uint JobStatusUserIntervention = 0x400;
    private const uint JobStatusComplete = 0x1000;
    private const uint JobControlDelete = 5;
    private const uint DriverXps = 0x2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PrinterInfo2
    {
        public string? ServerName;
        public string? PrinterName;
        public string? ShareName;
        public string? PortName;
        public string? DriverName;
        public string? Comment;
        public string? Location;
        public IntPtr DevMode;
        public string? SepFile;
        public string? PrintProcessor;
        public string? DataType;
        public string? Parameters;
        public IntPtr SecurityDescriptor;
        public uint Attributes;
        public uint Priority;
        public uint DefaultPriority;
        public uint StartTime;
        public uint UntilTime;
        public uint Status;
        public uint Jobs;
        public uint AveragePagesPerMinute;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocInfo1
    {
        public string DocName;
        public string? OutputFile;
        public string DataType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobInfo1
    {
        public uint JobId;
        public IntPtr PrinterName;
        public IntPtr MachineName;
        public IntPtr UserName;
        public IntPtr Document;
        public IntPtr DataType;
        public IntPtr StatusText;
        public uint Status;
        public uint Priority;
        public uint Position;
        public uint TotalPages;
        public uint PagesPrinted;
        public long SubmittedDate;
        public long SubmittedTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DriverInfo8
    {
        public uint Version;
        public IntPtr Name;
        public IntPtr Environment;
        public IntPtr DriverPath;
        public IntPtr DataFile;
        public IntPtr ConfigFile;
        public IntPtr HelpFile;
        public IntPtr DependentFiles;
        public IntPtr MonitorName;
        public IntPtr DefaultDataType;
        public IntPtr PreviousNames;
        public uint DriverDateLow;
        public uint DriverDateHigh;
        public ulong DriverVersion;
        public IntPtr MfgName;
        public IntPtr OemUrl;
        public IntPtr HardwareId;
        public IntPtr Provider;
        public IntPtr PrintProcessor;
        public IntPtr VendorSetup;
        public IntPtr ColorProfiles;
        public IntPtr InfPath;
        public uint PrinterDriverAttributes;
    }

    [DllImport("winspool.drv", EntryPoint = "EnumPrintersW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumPrinters(uint flags, string? name, uint level, IntPtr buffer, uint size, out uint needed, out uint returned);

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenPrinter(string name, out IntPtr printer, IntPtr defaults);

    [DllImport("winspool.drv", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClosePrinter(IntPtr printer);

    [DllImport("winspool.drv", EntryPoint = "GetPrinterW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPrinter(IntPtr printer, uint level, IntPtr buffer, uint size, out uint needed);

    [DllImport("winspool.drv", EntryPoint = "GetPrinterDriverW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPrinterDriver(IntPtr printer, string? environment, uint level, IntPtr buffer, uint size, out uint needed);

    [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint StartDocPrinter(IntPtr printer, uint level, ref DocInfo1 document);

    [DllImport("winspool.drv", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartPagePrinter(IntPtr printer);

    [DllImport("winspool.drv", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WritePrinter(IntPtr printer, byte[] data, uint size, out uint written);

    [DllImport("winspool.drv", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndPagePrinter(IntPtr printer);

    [DllImport("winspool.drv", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndDocPrinter(IntPtr printer);

    [DllImport("winspool.drv", EntryPoint = "GetJobW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetJob(IntPtr printer, uint job, uint level, IntPtr buffer, uint size, out uint needed);

    [DllImport("winspool.drv", EntryPoint = "SetJobW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetJob(IntPtr printer, uint job, uint level, IntPtr info, uint command);
}
