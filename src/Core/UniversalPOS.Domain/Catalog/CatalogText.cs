using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Catalog;

/// <summary>Text helpers shared by catalog entities: SKU rules and search keys.</summary>
public static partial class CatalogText
{
    public const int SkuMaxLength = 30;

    /// <summary>SKU: 1–30 chars, letters, digits and . _ / -; stored upper case so "abc-1" and "ABC-1" are the same.</summary>
    public static string Sku(string? value)
    {
        var sku = Guard.Required(value, "SKU", SkuMaxLength).ToUpperInvariant();
        if (!SkuPattern().IsMatch(sku))
        {
            throw new DomainException("SKU may contain only letters, digits and . _ / - (no spaces), e.g. COKE-330.");
        }

        return sku;
    }

    /// <summary>Lower case, accents removed (Ñ → n), single spaces. Used for "name contains" search.</summary>
    public static string SearchKey(params string?[] parts)
    {
        var joined = string.Join(' ', parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        var decomposed = joined.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastWasSpace = true;
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                }

                lastWasSpace = true;
                continue;
            }

            sb.Append(char.ToLowerInvariant(c));
            lastWasSpace = false;
        }

        return sb.ToString().TrimEnd();
    }

    [GeneratedRegex("^[A-Z0-9][A-Z0-9._/-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex SkuPattern();
}
