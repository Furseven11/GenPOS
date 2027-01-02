using System.Globalization;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Admin.Portal;

/// <summary>The counters' logs in the owner's words (docs/SPRINT-35.md): what happened, and a line of details.</summary>
internal static class LogWords
{
    /// <summary>The filter, in the order it shows.</summary>
    public static readonly IReadOnlyList<(string Key, string Name, string Icon)> Kinds =
    [
        (DeviceLogKinds.SignIn, "Sign-ins & approvals", "lock"),
        (DeviceLogKinds.Sales, "Sales & orders", "sell"),
        (DeviceLogKinds.Cash, "Cash & expenses", "cash_drawer"),
        (DeviceLogKinds.Stock, "Stock & suppliers", "stock"),
        (DeviceLogKinds.Products, "Products & prices", "products"),
        (DeviceLogKinds.Settings, "Staff & settings", "settings"),
        (DeviceLogKinds.Device, "Sync & app", "sync"),
    ];

    public static string Icon(string kind) => Kinds.FirstOrDefault(k => k.Key == kind).Icon ?? "settings";

    public static (string What, string Details) Of(PortalLogRow row, TimeZoneInfo zone)
    {
        var f = new Facts(row.Line.Facts, row.Line.Before);
        var name = row.Subject ?? f["name"] ?? f["displayName"] ?? f["username"];
        var (what, details) = Tell(row, f, name, zone);
        IEnumerable<string?> all = row.ApprovedBy is { } by && row.Line.Action != "approval.granted" ? [.. details, "approved by " + by] : details;
        return (what, Join(all));
    }

    private static (string, string?[]) Tell(PortalLogRow row, Facts f, string? name, TimeZoneInfo zone)
    {
        var a = row.Line.Action;
        switch (a)
        {
            // Sign-ins and approvals
            case "session.signed_in": return ("Signed in", [Method(f["method"])]);
            case "session.signed_out": return ("Signed out", []);
            case "session.auto_locked": return ("Locked by itself", ["not used for a while"]);
            case "session.resumed": return ("Unlocked", [Method(f["method"])]);
            case "session.sign_in_failed":
                return ("Sign-in failed", [f["reason"] switch
                {
                    "unknown_user" => "no such user name",
                    "disabled" => "this person is switched off",
                    "locked" => "locked after wrong tries",
                    "no_store_access" => "no access to this branch",
                    _ => "wrong PIN or password",
                }, f["failedAttempts"] is { } tries && tries != "0" ? $"try {tries}" : null]);
            case "user.locked_out": return ("Locked after wrong PINs", []);
            case "user.unlocked": return ($"Unlocked {name ?? "a user"}", []);
            case "approval.granted": return ("Approved a request", [Permission(f["permission"]), row.Requester is { } r ? "for " + r : null]);
            case "approval.denied": return ("Approval refused", [Permission(f["permission"]), Why(f["reason"]), row.Requester is { } q ? "asked by " + q : null]);
            case "permission.denied": return ("Not allowed", [Permission(f["permission"])]);

            // Sales and orders
            case "sale.completed": return ($"Sale {f.Peso("total")}", [f["sale"], f["items"] is { } n ? Many(n, "item") : null]);
            case "sale.voided": return ($"Voided a sale of {f.Peso("total")}", [f["sale"], Said(f["reason"])]);
            case "sale.returned": return ($"Refunded {f.Peso("refund")}", [f["sale"], Said(f["reason"])]);
            case "sale.manual_invoice_recorded": return ($"Replaced a sale of {f.Peso("amount")} with a handwritten invoice", [f["sale"], f["manual"], Said(f["reason"])]);
            case "sale.reprinted": return ("Reprinted a receipt", [f["sale"]]);
            case "customer.created": return ($"Added customer {name}", [f["code"]]);
            case "customer.updated": return ($"Changed customer {name}", [f.Change("name", "name"), f.Change("creditLimit", "credit limit", true), f.Change("termsDays", "days to pay")]);
            case "customer.imported": return ("Imported customers", [Many(f["rows"], "row")]);
            case "customer.payment": return ($"Took a payment of {f.Peso("amount")}", [name, f["number"], f["balance"] is null ? null : "still owes " + f.Peso("balance")]);
            case "customer.payment_voided": return ($"Voided a payment of {f.Peso("amount")}", [name, f["payment"], Said(f["reason"])]);
            case "customer.payment_reprinted": return ("Reprinted a payment slip", [name, f["payment"]]);
            case "customer.adjusted": return ($"Corrected a balance by {f.Peso("amount")}", [name, Said(f["reason"])]);
            case "food.order.opened": return ($"Opened order {f["order"]}", []);
            case "food.order.sent": return ($"Sent order {f["order"]} to the kitchen", [Many(f["items"], "item")]);
            case "food.order.paid": return ($"Order {f["order"]} paid", [f["sale"]]);
            case "food.order.part_paid": return ($"Order {f["order"]} partly paid", [f["sale"]]);
            case "food.order.cancelled": return ($"Cancelled order {f["order"]}", [Said(f["reason"])]);
            case "food.order.item_cancelled": return ($"Cancelled {f["quantity"]} × {f["item"]}", [$"order {f["order"]}", Said(f["reason"])]);
            case "food.order.merged": return ($"Joined order {f["from"]} with {f["into"]}", []);
            case "food.order.item_moved": return ($"Moved {f["item"]}", [$"from order {f["from"]} to {f["into"]}"]);
            case "food.bill.printed": return ($"Printed the bill of order {f["order"]}", [f.Peso("total")]);
            case "food.bill.reprinted": return ($"Printed the bill of order {f["order"]} again", [f.Peso("total")]);
            case "food.ticket.reprinted": return ($"Printed the kitchen ticket of order {f["order"]} again", []);
            case "service.recorded": return ($"{Spaced(f["kind"] ?? "Service")} {f.Peso("amount")}", [f["provider"], f["number"], f["fee"] is { } fee && fee != "0" ? "fee " + f.Peso("fee") : null]);
            case "service.voided": return ($"Voided a service of {f.Peso("amount")}", [f["number"], Said(f["reason"])]);
            case "service.account_viewed": return ("Looked at an account number", [f["number"]]);

            // Cash and expenses
            case "cash.shift_opened": return ("Opened the shift", [f["number"], "starting cash " + f.Peso("startingFund")]);
            case "cash.shift_closed":
                return ("Closed the shift", [f["number"], f.Number("overShort") switch
                {
                    < 0 => "short by " + Fmt.Peso(-f.Number("overShort")),
                    > 0 => "over by " + Fmt.Peso(f.Number("overShort")),
                    _ => "cash is exact",
                }, "counted " + f.Peso("counted"), Said(f["reason"])]);
            case "cash.cashin": return ($"Put {f.Peso("amount")} in the drawer", [Reason(f["reason"]), Said(f["note"])]);
            case "cash.cashout": return ($"Took {f.Peso("amount")} out of the drawer", [Reason(f["reason"]), Said(f["note"])]);
            case "cash.nosale": return ("Opened drawer, no sale", [Said(f["note"])]);
            case "readings.z_taken": return ("Ended the day (Z-reading)", [f["number"], "net sales " + f.Peso("net")]);
            case "expense.recorded": return ($"Recorded an expense of {f.Peso("amount")}", [f["number"], f["paidFrom"] is { } from ? "paid from " + Spaced(from).ToLowerInvariant() : null]);
            case "expense.voided": return ($"Voided an expense of {f.Peso("amount")}", [f["number"], Said(f["reason"])]);
            case "service.wallet_topup": return ($"Added {f.Peso("amount")} to {f["code"]}", [Said(f["note"])]);
            case "service.wallet_withdraw": return ($"Took {f.Peso("amount")} from {f["code"]}", [Said(f["note"])]);
            case "service.wallet_reconciled": return ($"Checked the balance of {f["code"]}", [f.Number("difference") == 0 ? "exact" : "difference " + f.Peso("difference"), Said(f["reason"])]);
            case "supplier.paid": return ($"Paid a supplier {f.Peso("amount")}", [name, f["number"]]);
            case "supplier.payment_voided": return ($"Voided a supplier payment of {f.Peso("amount")}", [name, Said(f["reason"])]);

            // Stock and suppliers
            case "stock.delivery_posted": return ("Received a delivery", [f["supplier"], f["number"], Service(f["service"]), Many(f["lines"], "item"), f.Peso("value")]);
            case "stock.opening_posted": return ("Entered opening stock", [f["number"], Many(f["lines"], "item")]);
            case "stock.adjustment_posted": return ("Corrected stock", [f["number"], Many(f["lines"], "item"), StockWords.Reason(f["reason"])]);
            case "stock.conversion_posted": return ("Repacked stock", [f["number"]]);
            case "stock.servicetransfer_posted":
                return ($"Moved stock from {Service(f["service"])} to {Service(f["toService"])}", [f["number"], Many(f["lines"], "movement")]);
            case "stock.count_posted": return ("Counted stock", [f["number"], Many(f["lines"], "difference")]);
            case "stock.document_reversed": return ($"Cancelled stock entry {f["original"]}", [f["reversal"]]);
            case "stock.expiry_taken_out": return ($"Took {f["found"]} {name} out of stock: expired or about to", [Day(f["expiresOn"]), f["number"]]);
            case "stock.expiry_added": return ($"Added an expiration date to {name}", [f["quantity"], Day(f["expiresOn"])]);
            case "stock.expiry_removed": return ($"Removed an expiration date of {name}", [Day(f["expiresOn"])]);
            case "stock.expiry_warning_set": return ("Changed the warning before the expiration date", [f["days"] is { } days ? $"{days} days before" : null]);
            case "stock.reorder_level_set": return ("Set a low-stock level", [name, f.Change("reorderLevel", null) ?? f["reorderLevel"]]);
            case "stock.reorder_levels_imported": return ("Imported low-stock levels", [Many(f["count"], "item")]);
            case "stock.transfer_sent": return ("Sent stock to another branch", [f["number"]]);
            case "stock.transfer_received": return ("Received stock from another branch", [f["number"], Said(f["note"])]);
            case "stock.transfer_cancelled": return ("Cancelled a transfer", [f["number"], Said(f["note"])]);
            case "stock.transfer_put_back": return ("Put missing transfer goods back", [f["number"], Said(f["note"])]);
            case "stock.transfer_loss": return ("Transfer goods written off as lost", [f["number"], Said(f["note"])]);
            case "stock.transfer_receipt_reversed": return ("Took back a transfer receipt", [f["number"], Said(f["note"])]);
            case "purchase_order.saved": return ("Saved a purchase order", [f["number"], f.Peso("total")]);
            case "purchase_order.ordered": return ("Ordered from a supplier", [f["number"], f.Peso("total")]);
            case "purchase_order.cancelled": return ("Cancelled a purchase order", [f["number"]]);
            case "supplier.created": return ($"Added supplier {name}", [f["code"]]);
            case "supplier.updated": return ($"Changed supplier {name}", [f.Change("name", "name"), f.Change("termsDays", "days to pay")]);
            case "supplier.adjusted": return ($"Corrected a supplier balance by {f.Peso("amount")}", [name, Said(f["reason"])]);

            // Products and prices
            case "price.set":
                return ($"Price of {name ?? f["sku"]}{(Service(f["service"]) is { } at ? $" in {at}" : string.Empty)}", [f.Was("amount") is { } was ? $"{Fmt.Peso(was)} to {f.Peso("amount")}" : f["amount"] is null ? "no price any more" : f.Peso("amount")]);
            case "price_breaks.set": return ($"Quantity prices of {name ?? f["sku"]}", []);
            case "product.created": return ($"Added {name ?? f["sku"]}", [f["sku"]]);
            case "product.updated": return ($"Changed {name ?? f["sku"]}", [f.Change("name", "name")]);
            case "product.activated": return ($"{name ?? "A product"} is sold again", []);
            case "product.deactivated": return ($"{name ?? "A product"} is not sold any more", []);
            case "product.barcode_added": return ($"Added a barcode to {name ?? "a product"}", [f["code"]]);
            case "product.barcode_removed": return ($"Removed a barcode from {name ?? "a product"}", [f["code"]]);
            case "product.photo_set": return ($"Changed the picture of {name ?? f["sku"]}", []);
            case "catalog.imported": return ("Imported products", []);
            case "menu.available": return ("Dishes back on the menu", []);
            case "menu.sold_out": return ("Dishes marked sold out", []);

            // Staff and settings
            case "user.created": return ($"Added {name ?? "a person"}", []);
            case "user.updated": return ($"Changed {name ?? "a person"}", [f.Change("displayName", "name")]);
            case "user.pin_reset": return ($"Reset the PIN of {name ?? "a person"}", []);
            case "user.pin_changed": return ("Changed their own PIN", []);
            case "user.password_changed": return ("Changed their own password", []);
            case "user.password_set": return ($"Set a password for {name ?? "a person"}", []);
            case "user.password_removed": return ($"Removed the password of {name ?? "a person"}", []);
            case "user.enabled": return ($"Switched {name ?? "a person"} on", []);
            case "user.disabled": return ($"Switched {name ?? "a person"} off", []);
            case "user.fingerprint_turned_on": return ("Turned fingerprint on", []);
            case "user.fingerprint_turned_off": return ("Turned fingerprint off", []);
            case "user.owner_created" or "user.first_admin_created" or "user.owner_set_up_on_device": return ($"Set up {name ?? "the owner"} on this counter", []);
            case "role.created": return ($"Added the role {name}", []);
            case "role.updated": return ($"Changed what the role {name} may do", []);
            case "role.permissions_upgraded": return ("New rights came with an app update", []);
            case "settings.security_updated": return ("Changed the sign-in and security settings", []);
            case "settings.counter_updated": return ("Took over the settings you saved on the portal", []);
            case "settings.cash_updated": return ("Changed the cash settings", []);
            case "settings.discounts_updated": return ("Changed the discount settings", []);
            case "settings.expenses_updated": return ("Changed the expense settings", []);
            case "settings.food_updated" or "settings.fastfood.updated": return ("Changed the food settings", []);
            case "settings.services_updated": return ("Changed the wallets and fees", []);
            case "settings.modules.updated": return ("Switched modules on or off", []);
            case "settings.last_piece_updated": return ("Changed the last-piece check", []);
            case "settings.order_letter": return ($"Order letter is now {f["letter"]}", []);
            case "business.profile_updated": return ("Changed the business details", []);
            case "business.created_offline": return ("Created the business", []);
            case "bir.registration_saved": return ("Saved the BIR registration", []);
            case "bir.registration_cleared": return ("Cleared the BIR registration", []);
            case "bir_report.exported" or "monthly_sales.exported" or "discount_register.exported": return ("Exported a report", [Many(f["rows"], "row")]);
            case "bir_report.viewed": return ("Opened a BIR sales book", []);
            case "audit.exported": return ("Exported the activity log", [Many(f["rows"], "line")]);
            case "audit.printed": return ("Printed the activity log", []);
            case "ejournal.exported": return ("Exported the e-journal", [Many(f["rows"], "document")]);
            case "backup.exported": return ("Saved a backup file", []);
            case "backup.moved_out": return ("Moved this counter's data to another device", []);
            case "backup.restored": return ("Restored a backup", []);
            case "backup.automatic_set": return ("Changed the automatic backup", []);
            case "backup.products_imported": return ("Copied products from a backup", []);

            // Sync and app
            case "sync.back_online":
                return ("Back online", [DateTimeOffset.TryParse(f["since"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var since)
                    ? $"no sync since {Fmt.When(since, zone)}" : null]);
            case "sync.warning_hours_set": return ("Changed the sync warning", [Many(f["hours"], "hour")]);
            case "app.updated": return ($"App updated to {f["to"]}", ["was " + f["from"]]);
            case "app.problem": return ("The app had an error", [f["place"]]);
            case "business.linked_to_cloud": return ("Linked to your account", []);
            case "device.joined_account": return ("Joined your account", []);
            case "device.reconnected": return ("Reconnected to your account", []);
            case "device.revoked_by_cloud": return ("Blocked, or no longer in the account", []);
            case "device.left_branch": return ("Moved to another branch", [f["toBranch"]]);
            case "terminal.continued": return ("Continues another counter's numbers", [f["fromName"]]);
            default: return (Plain(a), [name ?? f["title"] ?? f["itemName"], f["number"], f["amount"] is null ? null : f.Peso("amount"), Said(f["reason"])]);
        }
    }

    /// <summary>An action this portal has no words for yet, from a newer app: <c>jobs.unit_settled</c> is "Jobs: unit settled".</summary>
    private static string Plain(string action)
    {
        var parts = action.Replace('_', ' ').Split('.', 2);
        var place = parts[0] switch
        {
            "selforder" => "Self-ordering",
            "serials" => "Serial numbers",
            "quotes" => "Quotations",
            var other => char.ToUpperInvariant(other[0]) + other[1..],
        };
        return place + (parts.Length > 1 ? ": " + parts[1].Replace('.', ' ') : string.Empty);
    }

    private static string Join(IEnumerable<string?> parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static string? Method(string? method) => method switch
    {
        "pin" => "with PIN",
        "password" or "owner_password" => "with password",
        "fingerprint" => "with fingerprint",
        _ => null,
    };

    private static string? Permission(string? key) => Permissions.All.FirstOrDefault(p => p.Key == key)?.Description ?? key;

    private static string? Why(string? reason) => reason switch
    {
        "self_approval" => "own request",
        "approver_not_permitted" => "that person can't approve this",
        "locked" => "locked after wrong tries",
        null => null,
        _ => "wrong PIN",
    };

    private static string? Reason(string? reason) => reason switch
    {
        "ChangeFund" => "change fund",
        "Pickup" => "cash pickup",
        "SupplierPayment" => "supplier payment",
        "ServiceFloat" => "e-wallet balance",
        "Other" or null => null,
        _ => reason.ToLowerInvariant(),
    };

    /// <summary>Words somebody typed.</summary>
    private static string? Said(string? text) => string.IsNullOrWhiteSpace(text) ? null : $"“{text}”";

    /// <summary>"2027-01-31" as "expiration date Jan 31, 2027".</summary>
    private static string? Day(string? date) => DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
        ? "expiration date " + day.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) : date;

    private static string? Many(string? count, string word) => count is null ? null : $"{count} {word}{(count == "1" ? string.Empty : "s")}";

    /// <summary>CashIn is "Cash in".</summary>
    /// <summary>The service an event is about; null when there is none (older apps).</summary>
    private static string? Service(string? area) =>
        Enum.TryParse<BusinessArea>(area, out var a) && a is not BusinessArea.None and not BusinessArea.All ? BusinessAreas.Title(a) : null;

    private static string Spaced(string word) =>
        string.Concat(word.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));

    private readonly record struct Facts(IReadOnlyDictionary<string, string> Now, IReadOnlyDictionary<string, string> Before)
    {
        public string? this[string name] => Now.GetValueOrDefault(name);

        public decimal Number(string name) => Read(Now.GetValueOrDefault(name)) ?? 0;

        public decimal? Was(string name) => Read(Before.GetValueOrDefault(name));

        public string Peso(string name) => Fmt.Peso(Number(name));

        /// <summary>"credit limit ₱500.00 to ₱1,000.00", or null when it didn't change.</summary>
        public string? Change(string name, string? label, bool money = false)
        {
            if (Before.GetValueOrDefault(name) is not { } was || Now.GetValueOrDefault(name) is not { } now)
            {
                return null;
            }

            var text = money ? $"{Fmt.Peso(Read(was) ?? 0)} to {Fmt.Peso(Read(now) ?? 0)}" : $"{was} to {now}";
            return label is null ? text : $"{label} {text}";
        }

        private static decimal? Read(string? text) => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
