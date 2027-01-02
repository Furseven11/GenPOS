using System.Security.Cryptography;
using UniversalPOS.Infrastructure.SelfOrdering;

namespace UniversalPOS.Cloud.Api.StoreOrders;

/// <summary>The files of the customers' ordering pages. They are inside the program; the fonts are those of the food menu's page.</summary>
public static class StorePage
{
    /// <summary>Everything is ours, except Cloudflare's CAPTCHA, which draws itself in a frame.</summary>
    public const string Policy = "default-src 'none'; script-src 'self' " + OrderHumanCheck.Host + "; frame-src " + OrderHumanCheck.Host
        + "; style-src 'self'; font-src 'self'; img-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private static readonly Dictionary<string, string> Types = new(StringComparer.Ordinal)
    {
        ["index.html"] = "text/html; charset=utf-8",
        ["home.html"] = "text/html; charset=utf-8",
        ["store.css"] = "text/css; charset=utf-8",
        ["store.js"] = "text/javascript; charset=utf-8",
        ["logo.svg"] = "image/svg+xml",
    };

    private static readonly Dictionary<string, (string Type, byte[] Body, string Tag)> Files = Types.ToDictionary(t => t.Key, t => Load(t.Key, t.Value));

    public static (string Type, byte[] Body, string Tag)? Find(string name)
    {
        if (Files.TryGetValue(name, out var file))
        {
            return file;
        }

        return name.EndsWith(".woff2", StringComparison.Ordinal) && OrderPage.Find(name) is { } font ? (font.ContentType, font.Body, TagOf(font.Body)) : null;
    }

    private static (string, byte[], string) Load(string name, string type)
    {
        using var stream = typeof(StorePage).Assembly.GetManifestResourceStream("storeorder/" + name)
                           ?? throw new InvalidOperationException($"The ordering page's file {name} is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return (type, copy.ToArray(), TagOf(copy.ToArray()));
    }

    private static string TagOf(byte[] body) => $"\"{Convert.ToHexString(SHA256.HashData(body))[..24]}\"";
}
