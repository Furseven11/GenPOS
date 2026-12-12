using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Converters;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Audit;

/// <summary>hash = SHA-256(prev_hash + canonical entry), lower-case hex.</summary>
internal static class AuditHash
{
    public static readonly string Genesis = new('0', 64);

    public static string Compute(AuditLogRecord r)
    {
        const char sep = '\u001f';
        var canonical = string.Join(sep,
            r.Sequence.ToString(CultureInfo.InvariantCulture),
            r.Id.ToString("D"),
            UtcDateTimeOffsetToStringConverter.ToText(r.OccurredAt),
            r.TenantId?.ToString("D") ?? string.Empty,
            r.BranchId?.ToString("D") ?? string.Empty,
            r.DeviceId?.ToString("D") ?? string.Empty,
            r.UserId?.ToString("D") ?? string.Empty,
            r.Action,
            r.EntityType,
            r.EntityId.ToString("D"),
            r.OldValues ?? string.Empty,
            r.NewValues ?? string.Empty);

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(r.PrevHash + canonical));
        return Convert.ToHexStringLower(bytes);
    }
}
