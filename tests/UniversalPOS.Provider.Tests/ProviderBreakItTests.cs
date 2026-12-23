using System.Net;
using static UniversalPOS.Provider.Tests.ProviderFactory;

namespace UniversalPOS.Provider.Tests;

/// <summary>Sprint 18: nonsense typed on purpose. Nothing may end in a server error.</summary>
[Collection(ProviderCollection.Name)]
public sealed class ProviderBreakItTests(ProviderFactory factory)
{
    [Fact]
    public async Task Nonsense_never_ends_in_a_server_error()
    {
        var (client, _) = await factory.SignedInAsync();
        var (account, _, _) = await factory.ClientAsync();
        var failed = new List<string>();
        string[] typed = ["a\0b", "'; DROP TABLE users;--", new('x', 5000), "-5", "99999999999999999999999999", "\uD800", "0001-01-01", "9999-12-31", "   "];
        foreach (var t in typed)
        {
            var q = Uri.EscapeDataString(t);
            var part = Uri.EscapeDataString(t.Replace("\0", string.Empty, StringComparison.Ordinal)); // the web server itself refuses these in a path
            foreach (var path in new[] { $"/clients?q={q}", $"/clients?show={q}&sort={q}", $"/problems?show={q}", $"/clients/{account}/records?tab={q}&period={q}", $"/features/{part}", $"/clients/{part}", $"/login?email={q}" })
            {
                using var answer = await client.GetAsync(new Uri(path, UriKind.Relative));
                Check(answer, path);
            }

            Check(await PostAsync(client, "/clients/new", new() { ["business"] = t, ["owner"] = t, ["email"] = t, ["phone"] = t, ["note"] = t, ["plan"] = t, ["module"] = t, ["ends"] = t, ["stores"] = t, ["devices"] = t }), "new " + t);
            Check(await PostAsync(client, "/clients/new", new() { ["business"] = t, ["owner"] = t, ["email"] = $"o{Guid.NewGuid():N}@example.com", ["phone"] = t, ["note"] = t, ["plan"] = "TRIAL", ["module"] = "store" }), "new, right email " + t);
            Check(await PostAsync(client, $"/clients/{account}", new() { ["business"] = t, ["owner"] = t, ["phone"] = t, ["note"] = t }, "notes"), "notes " + t);
            Check(await PostAsync(client, $"/clients/{account}", new() { ["days"] = t }, "extend"), "extend " + t);
            Check(await PostAsync(client, $"/clients/{account}", new() { ["module"] = t }, "modules"), "modules " + t);
            Check(await PostAsync(client, $"/clients/{account}/service", new() { ["plan"] = t, ["ends"] = t, ["stores"] = t, ["devices"] = t }), "service " + t);
            Check(await PostAsync(client, $"/clients/{account}/suspend", new() { ["reason"] = t, ["code"] = t }), "suspend " + t);
            Check(await PostAsync(client, $"/clients/{account}/records", new() { ["reason"] = t }, "ask"), "ask " + t);
            var stranger = factory.Browser();
            Check(await PostAsync(stranger, "/login", new() { ["email"] = t, ["password"] = t }), "login " + t);
        }

        failed.ShouldBeEmpty();

        void Check(HttpResponseMessage answer, string what)
        {
            if (answer.StatusCode >= HttpStatusCode.InternalServerError)
            {
                failed.Add($"{(int)answer.StatusCode} {what[..Math.Min(what.Length, 90)]}");
            }
        }
    }
}
