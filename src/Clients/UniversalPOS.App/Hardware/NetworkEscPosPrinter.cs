using System.Net.Sockets;
using System.Text;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Sales;

namespace UniversalPOS.App.Hardware;

/// <summary>
/// Builds ESC/POS for a thermal printer and sends it over the network (raw TCP, port 9100 on most LAN and Wi-Fi
/// printers). Text is sent as plain ASCII in the printer's standard font, so it works on any ESC/POS printer without a
/// code page set-up. Barcodes and QR codes use the printer's own commands. Bluetooth printers get the same bytes.
/// </summary>
public static class EscPos
{
    private static readonly byte[] Init = [0x1B, 0x40];
    private static readonly byte[] Cut = [0x1D, 0x56, 0x42, 0x00];
    private static readonly byte[] Drawer = [0x1B, 0x70, 0x00, 0x19, 0xFA];

    public static byte[] Receipt(ReceiptDocument receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        using var ms = new MemoryStream();
        ms.Write(Init);
#if BETA
        IReadOnlyList<ReceiptLine> lines = [.. UniversalPOS.App.Beta.BetaPaper.Mark, .. receipt.Lines, .. UniversalPOS.App.Beta.BetaPaper.Mark];
#else
        var lines = receipt.Lines;
#endif
        foreach (var line in lines)
        {
            if (line is ReceiptBarcodeLine barcode)
            {
                ms.Write(Barcode(barcode));
                continue;
            }

            if (line is ReceiptQrLine qr)
            {
                ms.Write(Qr(qr.Data, receipt.PaperWidth));
                continue;
            }

            // Render each line through the same text layout as the preview, then add emphasis around it.
            var text = ReceiptBuilder.ToText(new ReceiptDocument(receipt.PaperWidth, [line], false));
            var bold = line is ReceiptTextLine { Bold: true } or ReceiptColumnsLine { Bold: true };
            var center = line is ReceiptTextLine { Alignment: ReceiptAlignment.Center };
            var big = line is ReceiptTextLine { DoubleSize: true };
            ms.Write([0x1B, 0x45, (byte)(bold ? 1 : 0)]);
            ms.Write([0x1B, 0x61, (byte)(center ? 1 : 0)]);
            ms.Write([0x1D, 0x21, (byte)(big ? 0x01 : 0x00)]); // double height keeps the column count
            foreach (var t in text)
            {
                var s = center ? t.Trim() : t;
                ms.Write(Encoding.ASCII.GetBytes(ReceiptBuilder.ToPrinterAscii(s) + "\n"));
            }
        }

        ms.Write([0x1B, 0x45, 0x00, 0x1B, 0x61, 0x00, 0x1D, 0x21, 0x00]);
        if (receipt.Cut)
        {
            ms.Write(Cut);
        }

        return ms.ToArray();
    }

    public static byte[] OpenDrawer() => [.. Init, .. Drawer];

    /// <summary>
    /// The printer's own barcode command (GS k), centred, numbers printed below. EAN-13 for 12/13-digit codes when asked
    /// for, otherwise Code 128 (code set B), which takes any printable ASCII.
    /// </summary>
    public static byte[] Barcode(ReceiptBarcodeLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var data = ReceiptBuilder.ToPrinterAscii(line.Data.Trim());
        using var ms = new MemoryStream();
        ms.Write([0x1B, 0x61, 0x01]);            // centre
        ms.Write([0x1D, 0x68, 80]);              // height 80 dots
        ms.Write([0x1D, 0x77, 2]);               // module width 2
        ms.Write([0x1D, 0x48, 0x02]);            // human-readable numbers below
        var ean = string.Equals(line.Symbology, "EAN13", StringComparison.OrdinalIgnoreCase)
                  && data.Length is 12 or 13 && data.All(char.IsAsciiDigit);
        if (ean)
        {
            var digits = Encoding.ASCII.GetBytes(data[..12]); // the printer adds the check digit
            ms.Write([0x1D, 0x6B, 67, (byte)digits.Length]);
            ms.Write(digits);
        }
        else
        {
            var payload = Encoding.ASCII.GetBytes("{B" + (data.Length > 60 ? data[..60] : data));
            ms.Write([0x1D, 0x6B, 73, (byte)payload.Length]);
            ms.Write(payload);
        }

        ms.Write([0x0A, 0x1B, 0x61, 0x00]);
        return ms.ToArray();
    }

    /// <summary>The printer's own QR command (GS ( k, model 2, error level M), centred.</summary>
    public static byte[] Qr(string data, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(data);
        var bytes = Encoding.UTF8.GetBytes(data.Length > 300 ? data[..300] : data);
        var len = bytes.Length + 3;
        using var ms = new MemoryStream();
        ms.Write([0x1B, 0x61, 0x01]);
        ms.Write([0x1D, 0x28, 0x6B, 4, 0, 49, 65, 50, 0]);                                     // model 2
        ms.Write([0x1D, 0x28, 0x6B, 3, 0, 49, 67, (byte)(width == PaperWidth.Mm58 ? 5 : 6)]);   // module size
        ms.Write([0x1D, 0x28, 0x6B, 3, 0, 49, 69, 49]);                                        // error correction M
        ms.Write([0x1D, 0x28, 0x6B, (byte)(len % 256), (byte)(len / 256), 49, 80, 48]);        // store
        ms.Write(bytes);
        ms.Write([0x1D, 0x28, 0x6B, 3, 0, 49, 81, 48]);                                        // print
        ms.Write([0x0A, 0x1B, 0x61, 0x00]);
        return ms.ToArray();
    }

    public static async Task SendAsync(string host, int port, byte[] data, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var client = new TcpClient();
        await client.ConnectAsync(host, port, timeout.Token);
        await using var stream = client.GetStream();
        await stream.WriteAsync(data, timeout.Token);
        await stream.FlushAsync(timeout.Token);
    }
}
