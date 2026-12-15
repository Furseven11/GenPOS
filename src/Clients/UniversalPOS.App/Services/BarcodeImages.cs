using System.Buffers.Binary;
using System.IO.Compression;
using ZXing;
using ZXing.Common;

namespace UniversalPOS.App.Services;

/// <summary>
/// Barcode and QR pictures for the product label screen (Sprint 08b). ZXing.Net works out the black/white pattern; this
/// class writes it as a black-and-white PNG itself, so no graphics package is needed on Android or Windows.
/// </summary>
public static class BarcodeImages
{
    /// <summary>PNG of a 1D barcode: EAN-13 when <paramref name="symbology"/> is "EAN13", otherwise Code 128.</summary>
    public static byte[] BarcodePng(string code, string symbology, int width = 600, int height = 180)
    {
        var format = string.Equals(symbology, "EAN13", StringComparison.OrdinalIgnoreCase) ? BarcodeFormat.EAN_13 : BarcodeFormat.CODE_128;
        var matrix = new MultiFormatWriter().encode(code, format, width, height,
            new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 10 });
        return Png(matrix);
    }

    /// <summary>PNG of a QR code (error level M).</summary>
    public static byte[] QrPng(string data, int size = 360)
    {
        var matrix = new MultiFormatWriter().encode(data, BarcodeFormat.QR_CODE, size, size,
            new Dictionary<EncodeHintType, object>
            {
                [EncodeHintType.MARGIN] = 2,
                [EncodeHintType.ERROR_CORRECTION] = ZXing.QrCode.Internal.ErrorCorrectionLevel.M,
                [EncodeHintType.CHARACTER_SET] = "UTF-8",
            });
        return Png(matrix);
    }

    /// <summary>1-bit greyscale PNG (black = set module).</summary>
    internal static byte[] Png(BitMatrix matrix)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        int w = matrix.Width, h = matrix.Height, stride = (w + 7) / 8;
        var raw = new byte[(stride + 1) * h];
        for (var y = 0; y < h; y++)
        {
            var row = y * (stride + 1);
            raw[row] = 0; // filter: none
            for (var x = 0; x < w; x++)
            {
                if (!matrix[x, y])
                {
                    raw[row + 1 + (x >> 3)] |= (byte)(0x80 >> (x & 7)); // 1 = white in greyscale
                }
            }
        }

        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, w);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), h);
        header[8] = 1; // bit depth
        header[9] = 0; // greyscale
        Chunk(ms, "IHDR", header);
        using (var z = new MemoryStream())
        {
            using (var deflate = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true))
            {
                deflate.Write(raw);
            }

            Chunk(ms, "IDAT", z.ToArray());
        }

        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = Crc32([.. typeBytes, .. data]);
        Span<byte> c = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(c, crc);
        s.Write(c);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    /// <summary>The PNG chunk CRC (ISO 3309 / zlib CRC-32).</summary>
    internal static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        }

        return c ^ 0xFFFFFFFFu;
    }
}
