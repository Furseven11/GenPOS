namespace UniversalPOS.Domain.Catalog;

/// <summary>
/// Business tax settings (versioned configuration). Defaults follow <c>CLAUDE.md</c> §6 until the owner confirms
/// the BIR registration: VAT-registered, shelf prices include VAT.
/// </summary>
public sealed record TaxSettings(bool VatRegistered = true, bool PricesIncludeVat = true)
{
    public static TaxSettings Default { get; } = new();
}
