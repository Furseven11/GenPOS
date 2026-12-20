using System.Text.Json;

namespace UniversalPOS.Application;

/// <summary>Serialises audit old/new values. Never pass secrets (PINs, passwords, hashes, tokens).</summary>
internal static class AuditJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Of<T>(T value) => JsonSerializer.Serialize(value, Options);
}
