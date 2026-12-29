using UniversalPOS.Admin.Components;

namespace UniversalPOS.Admin.Portal;

/// <summary>Plain words for a supplier's account (docs/SPRINT-29.md).</summary>
internal static class SupplierWords
{
    public static string Line(string type) => type switch
    {
        "Delivery" => "Delivery",
        "Payment" => "Payment",
        "DeliveryReversal" => "Delivery cancelled",
        "PaymentReversal" => "Payment taken back",
        _ => "Correction",
    };

    public static string Amount(decimal amount) => (amount < 0 ? "−" : "+") + Fmt.Peso(Math.Abs(amount));
}
