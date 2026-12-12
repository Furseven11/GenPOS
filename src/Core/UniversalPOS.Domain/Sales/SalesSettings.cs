namespace UniversalPOS.Domain.Sales;

/// <summary>A way to pay. <see cref="IsCash"/> methods take an amount tendered and give change.</summary>
public sealed record PaymentMethodSetting(string Code, string Name, bool IsCash, bool RequiresReference, bool Active = true);

/// <summary>Business sales settings (versioned configuration, never constants in code).</summary>
/// <param name="DiscountLimitPercent">Largest discount, as a percent of the line or sale, given without a manager.</param>
/// <param name="ReceiptFooter">Free text at the bottom of the receipt.</param>
public sealed record SalesSettings(
    IReadOnlyList<PaymentMethodSetting> PaymentMethods,
    decimal DiscountLimitPercent = 10m,
    string? ReceiptFooter = "Thank you! Please come again.")
{
    public static SalesSettings Default { get; } = new(
    [
        new("CASH", "Cash", IsCash: true, RequiresReference: false),
        new("GCASH", "GCash", IsCash: false, RequiresReference: true),
        new("MAYA", "Maya", IsCash: false, RequiresReference: true),
        new("CARD", "Card", IsCash: false, RequiresReference: true),
        new("BANK", "Bank transfer", IsCash: false, RequiresReference: true),
        new("OTHER", "Other", IsCash: false, RequiresReference: false),
    ]);

    public PaymentMethodSetting? Method(string code) =>
        PaymentMethods.FirstOrDefault(m => string.Equals(m.Code, code, StringComparison.OrdinalIgnoreCase));
}
