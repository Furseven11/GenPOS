using System.Globalization;
using System.Text;
using ZXing;
using ZXing.QrCode;

namespace UniversalPOS.Admin.Portal;

/// <summary>QR code as inline SVG (no image request, no third-party QR service: the secret never leaves the server).</summary>
public static class Qr
{
    public static string Svg(string text, int size = 220, string label = "QR code for the authenticator app")
    {
        var writer = new QRCodeWriter();
        var matrix = writer.encode(text, BarcodeFormat.QR_CODE, 0, 0, new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 2 });
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture,
            $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {matrix.Width} {matrix.Height}\" width=\"{size}\" height=\"{size}\" shape-rendering=\"crispEdges\" role=\"img\" aria-label=\"{label}\">");
        sb.Append(CultureInfo.InvariantCulture, $"<rect width=\"{matrix.Width}\" height=\"{matrix.Height}\" fill=\"#fff\"/><path fill=\"#0B1F3A\" d=\"");
        for (var y = 0; y < matrix.Height; y++)
        {
            for (var x = 0; x < matrix.Width; x++)
            {
                if (matrix[x, y])
                {
                    sb.Append(CultureInfo.InvariantCulture, $"M{x} {y}h1v1h-1z");
                }
            }
        }

        sb.Append("\"/></svg>");
        return sb.ToString();
    }
}
