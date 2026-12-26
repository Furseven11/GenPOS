using System.Net;
using UniversalPOS.Application.Abstractions.Hardware;

namespace UniversalPOS.Application.Food.SelfOrdering;

/// <summary>What customers scan to order on their own phone: a page to print, and a slip from the receipt printer.</summary>
/// <param name="MenuLink">The address in the menu's QR code.</param>
/// <param name="WifiCode">What the Wi-Fi's QR code holds, or null when the store left the Wi-Fi out.</param>
public sealed record OrderPoster(string StoreName, string MenuLink, string? WifiName, string? WifiCode, bool Online = false)
{
    private string Help => Online ? "Not opening? Check your internet, or order at the counter." : "Not opening? Join the store's Wi-Fi, turn mobile data off, and scan again.";

    /// <summary>A code that works with any internet, so it needs no Wi-Fi code.</summary>
    public static OrderPoster ForInternet(string storeName, string link) => new(storeName, link, null, null, true);

    public static OrderPoster For(string storeName, string tillAddress, int port, PhoneMenuSettings phones)
    {
        ArgumentNullException.ThrowIfNull(phones);
        return new OrderPoster(storeName, $"http://{tillAddress}:{port.ToString(System.Globalization.CultureInfo.InvariantCulture)}/m/{phones.Token}/", phones.WifiName,
            phones.WifiName is { } name ? $"WIFI:T:{(phones.WifiPassword is null ? "nopass" : "WPA")};S:{Escape(name)};{(phones.WifiPassword is { } p ? $"P:{Escape(p)};" : string.Empty)};" : null);
    }

    private static string Escape(string text) => string.Concat(text.Select(c => c is '\\' or ';' or ',' or ':' or '"' ? $"\\{c}" : c.ToString()));

    public ReceiptDocument ToReceipt(PaperWidth width)
    {
        var lines = new List<ReceiptLine>
        {
            new ReceiptTextLine(StoreName, ReceiptAlignment.Center, Bold: true),
            new ReceiptTextLine("Order on your phone", ReceiptAlignment.Center, Bold: true, DoubleSize: width == PaperWidth.Mm80),
            new ReceiptFeedLine(),
        };
        if (WifiCode is not null)
        {
            lines.Add(new ReceiptTextLine("1. Scan to join our Wi-Fi", ReceiptAlignment.Center, Bold: true));
            lines.Add(new ReceiptTextLine(WifiName!, ReceiptAlignment.Center));
            lines.Add(new ReceiptQrLine(WifiCode));
            lines.Add(new ReceiptFeedLine());
        }

        lines.Add(new ReceiptTextLine(Online ? "Scan for the menu" : WifiCode is null ? "Join our Wi-Fi, then scan" : "2. Scan for the menu", ReceiptAlignment.Center, Bold: true));
        lines.Add(new ReceiptQrLine(MenuLink));
        lines.Add(new ReceiptFeedLine());
        lines.Add(new ReceiptTextLine("Send your order, then pay at the counter.", ReceiptAlignment.Center));
        lines.Add(new ReceiptTextLine(Help, ReceiptAlignment.Center));
        lines.Add(new ReceiptFeedLine(3));
        return new ReceiptDocument(width, lines);
    }

    /// <summary>One A4 page without anything from the internet.</summary>
    /// <param name="qrPng">Makes the picture of a QR code.</param>
    public string ToHtml(Func<string, byte[]> qrPng)
    {
        ArgumentNullException.ThrowIfNull(qrPng);
        string Step(string title, string text, string code) =>
            $"<section><h2>{E(title)}</h2><img alt=\"QR code\" src=\"data:image/png;base64,{Convert.ToBase64String(qrPng(code))}\"><p>{E(text)}</p></section>";
        var steps = WifiCode is null ? Step("Scan for the menu", Online ? "Then send your order" : "Join our Wi-Fi first", MenuLink)
            : Step("1. Join our Wi-Fi", WifiName!, WifiCode) + Step("2. Scan for the menu", "Then send your order", MenuLink);
        return $$"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><title>{{E(StoreName)}}</title><style>
            @page { size: A4; margin: 14mm }
            body { margin: 0; font-family: Inter, "Segoe UI", Roboto, sans-serif; color: #0B1F3A; text-align: center }
            h1 { margin: 6mm 0 0; font-size: 20pt; font-weight: 600 }
            .big { margin: 4mm 0 12mm; font-size: 40pt; font-weight: 700; line-height: 1.1 }
            main { display: flex; justify-content: center; gap: 12mm }
            section { width: 80mm }
            h2 { margin: 0 0 4mm; font-size: 18pt }
            img { width: 78mm; height: 78mm; image-rendering: pixelated }
            section p { margin: 3mm 0 0; font-size: 15pt; overflow-wrap: anywhere }
            .pay { margin: 14mm 0 0; font-size: 22pt; font-weight: 700 }
            .help { margin: 6mm 0 0; font-size: 12pt; color: #475467 }
            </style></head><body>
            <h1>{{E(StoreName)}}</h1><p class="big">Order on your phone</p>
            <main>{{steps}}</main>
            <p class="pay">Pay at the counter</p><p class="help">{{E(Help)}}</p>
            </body></html>
            """;
    }

    private static string E(string text) => WebUtility.HtmlEncode(text);
}
