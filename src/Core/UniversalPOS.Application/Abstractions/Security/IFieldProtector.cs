namespace UniversalPOS.Application.Abstractions.Security;

/// <summary>
/// Field-level protection for sensitive personal data (ID numbers, TINs): authenticated encryption with a per-device key
/// held in the platform key store (docs/SECURITY.md). <see cref="LookupAsync"/> gives a keyed hash so a value can be
/// found again without decrypting every row.
/// </summary>
public interface IFieldProtector
{
    Task<string> ProtectAsync(string plainText, CancellationToken cancellationToken = default);

    Task<string> UnprotectAsync(string protectedText, CancellationToken cancellationToken = default);

    Task<string> LookupAsync(string purpose, string value, CancellationToken cancellationToken = default);
}
