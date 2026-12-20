using System.Globalization;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Catalog;

/// <summary>
/// Barcode text rules. GTIN shapes (EAN-8, UPC-A, EAN-13, GTIN-14) must have a correct check digit; any other
/// printable code (Code 128, Code 39, internal labels) is accepted as text.
/// </summary>
public static class BarcodeRules
{
    public const int MaxLength = 48;

    /// <summary>EAN-13 prefixes 20–29 are reserved for in-store use, so generated codes never clash with real GTINs.</summary>
    public const int InStorePrefixMin = 20;
    public const int InStorePrefixMax = 29;

    public static string Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new DomainException("Barcode is required.");
        }

        var value = code.Trim();
        if (value.Length > MaxLength)
        {
            throw new DomainException($"Barcode must be at most {MaxLength} characters.");
        }

        if (value.Any(c => c < '!' || c > '~'))
        {
            throw new DomainException("Barcode may contain only letters, digits and symbols, with no spaces.");
        }

        if (IsGtinShape(value) && !HasValidCheckDigit(value))
        {
            throw new DomainException($"Barcode {value} has a wrong check digit. Scan it again or type it carefully.");
        }

        return value.ToUpperInvariant();
    }

    public static bool IsGtinShape(string value) =>
        value.Length is 8 or 12 or 13 or 14 && value.All(char.IsAsciiDigit);

    /// <summary>GS1 mod-10 check digit over the whole code (last digit is the check digit).</summary>
    public static bool HasValidCheckDigit(string digits) =>
        digits.Length >= 2 && digits.All(char.IsAsciiDigit) && CheckDigit(digits[..^1]) == digits[^1] - '0';

    /// <summary>GS1 check digit for the digits before it.</summary>
    public static int CheckDigit(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var sum = 0;
        for (var i = 0; i < body.Length; i++)
        {
            // Weights alternate 3,1,3,... starting from the digit next to the check digit.
            var digit = body[body.Length - 1 - i] - '0';
            sum += digit * (i % 2 == 0 ? 3 : 1);
        }

        return (10 - (sum % 10)) % 10;
    }

    /// <summary>An in-store EAN-13: two-digit prefix 20–29, ten digits from <paramref name="number"/>, check digit.</summary>
    public static string InStoreEan13(int prefix, long number)
    {
        if (prefix is < InStorePrefixMin or > InStorePrefixMax)
        {
            throw new DomainException("In-store barcode prefix must be between 20 and 29.");
        }

        if (number is < 0 or > 9_999_999_999)
        {
            throw new DomainException("In-store barcode number is out of range.");
        }

        var body = prefix.ToString("00", CultureInfo.InvariantCulture) + number.ToString("0000000000", CultureInfo.InvariantCulture);
        return body + CheckDigit(body).ToString(CultureInfo.InvariantCulture);
    }
}
