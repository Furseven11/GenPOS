namespace UniversalPOS.Infrastructure.SelfOrdering;

/// <summary>The files of the page customers order on. They are inside the app; the kiosk, customers' phones and the server get the same ones.</summary>
public static class OrderPage
{
    /// <summary>The page is ours alone: nothing from elsewhere is loaded, run or sent, and no other page can hold it.</summary>
    private const string Policy = "default-src 'none'; script-src 'self'; style-src 'self'; font-src 'self'; img-src 'self'; connect-src 'self'; base-uri 'none'; "
        + "form-action 'none'; frame-ancestors 'none'";

    private static readonly Dictionary<string, string> Files = new(StringComparer.Ordinal)
    {
        ["index.html"] = "text/html; charset=utf-8",
        ["order.css"] = "text/css; charset=utf-8",
        ["order.js"] = "text/javascript; charset=utf-8",
        ["inter-400.woff2"] = "font/woff2",
        ["inter-600.woff2"] = "font/woff2",
        ["inter-700.woff2"] = "font/woff2",
    };

    /// <summary>The file with this name, or null.</summary>
    public static SmallHttpReply? Find(string name)
    {
        if (!Files.TryGetValue(name, out var type))
        {
            return null;
        }

        using var stream = typeof(OrderPage).Assembly.GetManifestResourceStream($"selforder/{name}")
                           ?? throw new InvalidOperationException($"The ordering page's file {name} is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return new SmallHttpReply(200, type, copy.ToArray(),
            [("Content-Security-Policy", Policy), ("Cache-Control", type == "font/woff2" ? "private, max-age=86400" : "no-cache")]);
    }

    /// <summary>For a QR code that is no longer used.</summary>
    public static SmallHttpReply Gone { get; } = new(404, "text/html; charset=utf-8", System.Text.Encoding.UTF8.GetBytes(
        "<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>Menu</title>"
        + "<h1>Please order at the counter</h1><p>This QR code is not in use now.</p></html>"), [("Content-Security-Policy", "default-src 'none'")]);
}
