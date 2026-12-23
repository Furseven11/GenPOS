namespace UniversalPOS.Domain.Sales;

/// <summary>A way to pay. <see cref="IsCash"/> methods take an amount tendered and give change.</summary>
public sealed record PaymentMethodSetting(string Code, string Name, bool IsCash, bool RequiresReference, bool Active = true)
{
    /// <summary>Code of the built-in "charge to account" (utang) method. It needs a customer and is not in the configurable list.</summary>
    public const string AccountCode = "ACCOUNT";

    /// <summary>Charge to the customer's account (Sprint 05b).</summary>
    public static PaymentMethodSetting Account { get; } = new(AccountCode, "Charge to account", IsCash: false, RequiresReference: false);

    /// <summary>The customer's deposit, used at pick-up (Sprint 14). Only with a reservation.</summary>
    public const string DepositCode = "DEPOSIT";

    /// <summary>The part a bank or lender pays the store later (Sprint 14).</summary>
    public const string InstallmentCode = "INSTALLMENT";

    public static PaymentMethodSetting Deposit { get; } = new(DepositCode, "Deposit used", IsCash: false, RequiresReference: false);

    public static PaymentMethodSetting Installment { get; } = new(InstallmentCode, "Installment", IsCash: false, RequiresReference: true);

    public bool IsAccount => string.Equals(Code, AccountCode, StringComparison.OrdinalIgnoreCase);
}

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

    /// <summary>A configured method, or the built-in <see cref="PaymentMethodSetting.Account"/> for its code.</summary>
    public PaymentMethodSetting? Method(string code) =>
        string.Equals(code, PaymentMethodSetting.AccountCode, StringComparison.OrdinalIgnoreCase)
            ? PaymentMethodSetting.Account
            : string.Equals(code, PaymentMethodSetting.DepositCode, StringComparison.OrdinalIgnoreCase) ? PaymentMethodSetting.Deposit
            : string.Equals(code, PaymentMethodSetting.InstallmentCode, StringComparison.OrdinalIgnoreCase) ? PaymentMethodSetting.Installment
            : PaymentMethods.FirstOrDefault(m => string.Equals(m.Code, code, StringComparison.OrdinalIgnoreCase));
}
