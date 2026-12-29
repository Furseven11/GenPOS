using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UniversalPOS.Contracts.Sync;

// Sprint 35: a device sends its audit trail, so the owner can read on the portal what happened on it.

/// <summary>One line of a device's audit trail, cut down to what the owner's Logs page shows.</summary>
/// <param name="Id">The audit entry's own id: sending it twice files it once.</param>
/// <param name="Sequence">Its place in the device's audit trail.</param>
/// <param name="Facts">Only names in <see cref="DeviceLogFacts.Known"/>.</param>
/// <param name="Before">The old values of the facts that changed.</param>
public sealed partial record DeviceLogEntryDto(Guid Id, long Sequence, DateTimeOffset OccurredAt, string Action, string EntityType, Guid EntityId,
    Guid? UserId, IReadOnlyDictionary<string, string>? Facts = null, IReadOnlyDictionary<string, string>? Before = null)
{
    public bool IsClean() => Id != Guid.Empty && Sequence >= 0 && Action is { Length: <= 60 } && Name().IsMatch(Action)
        && EntityType is { Length: <= 40 } && Name().IsMatch(EntityType);

    [GeneratedRegex(@"^[a-z][a-z0-9_]*(\.[a-z0-9_]+)*\z")]
    private static partial Regex Name();
}

/// <summary>Body of <c>POST /api/sync/logs</c>, signed like an upload.</summary>
public sealed record DeviceLogRequest(IReadOnlyList<DeviceLogEntryDto> Entries)
{
    public const int MaxEntries = 200;
}

/// <param name="Received">How many of the lines the server has now.</param>
public sealed record DeviceLogResponse(int Received);

/// <summary>
/// What may leave the device with a log line: numbers of documents, amounts, reasons and names of things. Customers' phone numbers,
/// reference numbers of e-wallet services, Wi-Fi passwords, addresses and whole settings are not in the list, so they stay on the device.
/// </summary>
public static class DeviceLogFacts
{
    public const int MaxLength = 160;

    public static readonly IReadOnlySet<string> Known = new HashSet<string>(StringComparer.Ordinal)
    {
        "added", "amount", "approvedBy", "appBalance", "balance", "code", "commission", "count", "counted", "counter", "creditLimit", "difference",
        "displayName", "effectiveFrom", "expected", "failedAttempts", "fee", "from", "fromBranch", "fromName", "hours", "into", "invoice", "item", "itemName",
        "items", "kind", "letter", "lines", "list", "method", "minutes", "name", "net", "note", "number", "order", "original", "outcome", "overShort",
        "paidFrom", "payment", "permission", "place", "prints", "provider", "quantity", "quantityInBase", "reason", "refund", "reorderLevel", "requester",
        "returnNumber", "reversal", "rows", "sale", "sentItems", "shift", "since", "sku", "slip", "startingFund", "step", "supplier", "termsDays",
        "ticket", "title", "to", "toBranch", "total", "unit", "updated", "username", "value", "version", "voidNumber",
    };

    /// <summary>The known facts of an audit entry's values. Lists and settings inside it are left out.</summary>
    public static Dictionary<string, string> Read(string? json)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
        {
            return facts;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            Take(doc.RootElement, facts);
            // Most product and staff entries hold their values one step down, next to who approved.
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("values", out var values))
            {
                Take(values, facts);
            }
        }
        catch (JsonException)
        {
            // An entry that can't be read is still shown, without its details.
        }

        return facts;
    }

    /// <summary>Checked again on the server: only known names, short, and nothing a database refuses.</summary>
    public static Dictionary<string, string> Clean(IReadOnlyDictionary<string, string>? facts) =>
        (facts ?? new Dictionary<string, string>()).Where(f => Known.Contains(f.Key) && !string.IsNullOrWhiteSpace(f.Value))
            .ToDictionary(f => f.Key, f => Short(f.Value), StringComparer.Ordinal);

    private static void Take(JsonElement values, Dictionary<string, string> facts)
    {
        if (values.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var p in values.EnumerateObject().Where(p => Known.Contains(p.Name)))
        {
            var text = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.Number => p.Value.TryGetDecimal(out var d) ? d.ToString("0.####", CultureInfo.InvariantCulture) : null,
                _ => null,
            };
            if (!string.IsNullOrWhiteSpace(text))
            {
                facts[p.Name] = Short(text);
            }
        }
    }

    private static string Short(string text)
    {
        var clean = new string(text.Select(c => char.IsControl(c) || char.IsSurrogate(c) ? ' ' : c).ToArray()).Trim();
        return clean.Length <= MaxLength ? clean : clean[..MaxLength];
    }
}
