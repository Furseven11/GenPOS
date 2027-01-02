using System.Globalization;

namespace UniversalPOS.Application.Sync;

/// <summary>What a log line is about, for the filter of the owner's Logs page. Kept with the line when it is filed.</summary>
public static class DeviceLogKinds
{
    public const string SignIn = "signin";
    public const string Sales = "sales";
    public const string Cash = "cash";
    public const string Stock = "stock";
    public const string Products = "products";
    public const string Settings = "settings";
    public const string Device = "device";

    public static readonly IReadOnlyList<string> All = [SignIn, Sales, Cash, Stock, Products, Settings, Device];

    public static string Of(string action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action switch
        {
            "user.locked_out" or "user.unlocked" or "permission.denied" => SignIn,
            "service.wallet_topup" or "service.wallet_withdraw" or "service.wallet_reconciled" or "supplier.paid" or "supplier.payment_voided" => Cash,
            "selforder.removed" or "selforder.removed_all" => Sales,
            _ => action.Split('.')[0] switch
            {
                "session" or "approval" => SignIn,
                "sale" or "customer" or "food" or "service" or "quotes" or "jobs" or "reservations" or "installments" => Sales,
                "cash" or "readings" or "expense" => Cash,
                "stock" or "supplier" or "purchase_order" or "serials" => Stock,
                "product" or "price" or "price_breaks" or "category" or "brand" or "unit" or "catalog" or "menu" => Products,
                "sync" or "app" or "device" or "terminal" => Device,
                _ => Settings,
            },
        };
    }

    /// <summary>Worth a look by the owner: something was taken back, refused, opened without a sale, or went wrong.</summary>
    public static bool NeedsLook(string action, IReadOnlyDictionary<string, string>? facts)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action switch
        {
            "sale.voided" or "sale.returned" or "sale.manual_invoice_recorded" or "bir.registration_cleared" or "expense.voided" or "service.voided" or "customer.payment_voided" or "supplier.payment_voided"
                or "customer.adjusted" or "supplier.adjusted" or "food.order.cancelled" or "food.order.item_cancelled" => true,
            "session.sign_in_failed" or "user.locked_out" or "approval.denied" or "permission.denied" => true,
            "cash.nosale" or "stock.transfer_loss" or "stock.document_reversed" => true,
            "app.problem" or "device.revoked_by_cloud" or "backup.restored" or "backup.moved_out" or "selforder.blocked" => true,
            "cash.shift_closed" => Differs(facts, "overShort"),
            "service.wallet_reconciled" => Differs(facts, "difference"),
            _ => false,
        };
    }

    private static bool Differs(IReadOnlyDictionary<string, string>? facts, string name) => facts?.GetValueOrDefault(name) is { } text
        && decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) && value != 0;
}
