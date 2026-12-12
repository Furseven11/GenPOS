using System.Net.Sockets;
using System.Text;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Sales;

namespace UniversalPOS.App.Hardware;

/// <summary>
/// Sends ESC/POS to a thermal printer on the network (raw TCP, port 9100 on most LAN printers). Text is sent as plain
/// ASCII in the printer's standard font, so it works on any ESC/POS printer without a code page set-up.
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
        foreach (var line in receipt.Lines)
        {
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
