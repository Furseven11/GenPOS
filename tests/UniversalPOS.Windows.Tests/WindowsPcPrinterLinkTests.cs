using System.Diagnostics;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Platforms;

namespace UniversalPOS.Windows.Tests;

/// <summary>
/// Prints through the real Windows spooler to a printer whose port is a file. CI installs that printer
/// (.github/workflows/ci.yml); on a PC without it these tests are skipped.
/// </summary>
public sealed class WindowsPcPrinterLinkTests
{
    private static readonly string Printer = Environment.GetEnvironmentVariable(PrinterFactAttribute.PrinterVariable) ?? string.Empty;
    private static readonly string Paper = Environment.GetEnvironmentVariable("UPOS_TEST_PRINTER_FILE") ?? string.Empty;

    private readonly WindowsPcPrinterLink _link = new();

    [PrinterFact]
    public async Task Lists_the_installed_printer_but_not_those_that_make_files()
    {
        var found = await _link.ListAsync();

        found.ShouldContain(new PcPrinterInfo(Printer, false, false));
        found.ShouldNotContain(p => p.Name.Contains("PDF") || p.Name.Contains("XPS"));
    }

    [PrinterFact]
    public async Task Every_byte_reaches_the_printer_unchanged()
    {
        // ESC/POS uses the whole range, also bytes that a text driver would change.
        byte[] sent = [0x1B, 0x40, .. Enumerable.Range(0, 256).Select(i => (byte)i), .. "Total 1,234.50\n"u8, 0x1D, 0x56, 0x42, 0x00];

        await _link.SendAsync(Printer, sent);

        (await ReadPaperAsync()).ShouldBe(sent);
    }

    [PrinterFact]
    public async Task A_paused_printer_is_refused_and_the_receipt_does_not_come_out_later()
    {
        await _link.SendAsync(Printer, "before"u8.ToArray());
        PrinterMethod("Pause");
        try
        {
            var error = await Should.ThrowAsync<IOException>(() => _link.SendAsync(Printer, "second copy"u8.ToArray()));
            error.Message.ShouldContain("paused");
        }
        finally
        {
            PrinterMethod("Resume");
        }

        await Task.Delay(1000);
        (await ReadPaperAsync()).ShouldBe("before"u8.ToArray());
    }

    [PrinterFact]
    public async Task A_printer_that_is_not_installed_gives_a_clear_message()
    {
        var error = await Should.ThrowAsync<IOException>(() => _link.SendAsync("No such printer", [0x0A]));
        error.Message.ShouldContain("was not found on this PC");
    }

    /// <summary>The spooler can hold the file for a moment after the job has left the queue.</summary>
    private static async Task<byte[]> ReadPaperAsync()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await File.ReadAllBytesAsync(Paper);
            }
            catch (IOException) when (attempt < 30)
            {
                await Task.Delay(100);
            }
        }
    }

    private static void PrinterMethod(string method)
    {
        using var process = Process.Start("powershell",
            ["-NoProfile", "-Command", $"Get-CimInstance Win32_Printer -Filter \"Name='{Printer}'\" | Invoke-CimMethod -MethodName {method}"]);
        process.WaitForExit();
        process.ExitCode.ShouldBe(0);
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class PrinterFactAttribute : FactAttribute
{
    public const string PrinterVariable = "UPOS_TEST_PRINTER";

    public PrinterFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PrinterVariable)))
        {
            Skip = "Needs the test printer that CI installs.";
        }
    }
}
