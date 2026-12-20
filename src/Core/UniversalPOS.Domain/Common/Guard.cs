using System.Text.RegularExpressions;

namespace UniversalPOS.Domain.Common;

internal static partial class Guard
{
    public static Guid ValidId(Guid id, string name)
    {
        if (id == Guid.Empty)
        {
            throw new DomainException($"{name} must not be empty.");
        }

        if (id.Version != 7)
        {
            throw new DomainException($"{name} must be a UUID v7 (Guid.CreateVersion7()).");
        }

        return id;
    }

    public static Guid NotEmpty(Guid id, string name) =>
        id == Guid.Empty ? throw new DomainException($"{name} must not be empty.") : id;

    public static string Required(string? value, string name, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainException($"{name} is required.");
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            throw new DomainException($"{name} must be at most {maxLength} characters.");
        }

        return trimmed;
    }

    public static string? Optional(string? value, string name, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return Required(value, name, maxLength);
    }

    /// <summary>Codes: 1–20 chars, upper-case letters, digits and hyphens. Normalised to upper case.</summary>
    public static string Code(string? value, string name)
    {
        var code = Required(value, name, 20).ToUpperInvariant();
        if (!CodePattern().IsMatch(code))
        {
            throw new DomainException($"{name} may contain only letters, digits and hyphens (no spaces), e.g. AZZY-STORE.");
        }

        return code;
    }

    public static DateTimeOffset Utc(DateTimeOffset value, string name) =>
        value.Offset != TimeSpan.Zero ? throw new DomainException($"{name} must be UTC.") : value;

    [GeneratedRegex("^[A-Z0-9](?:[A-Z0-9-]*[A-Z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
