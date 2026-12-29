namespace UniversalPOS.Domain.Identity;

/// <param name="Key">Stable key stored in <c>role_permissions</c>. Never rename a key once released.</param>
/// <param name="Approvable">A user without the permission can still do the action with a manager's approval.</param>
/// <param name="ReadOnly">Allowed while the device is read-only (for example after remote revocation).</param>
/// <param name="Since">Catalogue version that introduced the key. Upgraded installs grant new keys to the system roles
/// whose defaults include them, once (see <see cref="Permissions.CatalogVersion"/>).</param>
public sealed record PermissionDefinition(string Key, string Description, bool Approvable, bool ReadOnly = false, int Since = 1);

/// <summary>
/// The fixed catalogue of permission keys. Which role has which key is data (<see cref="Role"/>);
/// the keys themselves are code because the Application layer checks them.
/// </summary>
public static class Permissions
{
    public const string UsersManage = "users.manage";
    public const string RolesManage = "roles.manage";
    public const string BranchesManage = "branches.manage";
    public const string BusinessEdit = "business.edit";
    public const string BusinessLink = "business.link";
    public const string SettingsEdit = "settings.edit";
    public const string SecurityUnlockUser = "security.unlock_user";
    public const string AuditView = "audit.view";
    public const string CatalogManage = "catalog.manage";
    public const string PricesManage = "prices.manage";
    public const string InventoryView = "inventory.view";
    public const string InventoryReceive = "inventory.receive";
    public const string InventoryAdjust = "inventory.adjust";
    public const string InventoryCount = "inventory.count";
    public const string InventoryCostsView = "inventory.costs.view";
    public const string InventoryTransfer = "inventory.transfer";
    public const string SalesSell = "sales.sell";
    public const string SalesDiscount = "sales.discount";
    public const string SalesDiscountOverLimit = "sales.discount.over_limit";
    public const string SalesPriceOverride = "sales.price_override";
    public const string SalesVoid = "sales.void";
    public const string SalesReprint = "sales.reprint";
    public const string SalesViewAll = "sales.view_all";
    public const string CustomersView = "customers.view";
    public const string CustomersAdd = "customers.add";
    public const string CustomersManage = "customers.manage";
    public const string CustomersCharge = "customers.charge";
    public const string CustomersCreditOverLimit = "customers.credit_over_limit";
    public const string CustomersPayment = "customers.payment";
    public const string CustomersPaymentVoid = "customers.payment_void";
    public const string CustomersAdjust = "customers.adjust";
    public const string SalesReturn = "sales.return";
    public const string SalesSpecialDiscount = "sales.special_discount";
    public const string BirSettings = "bir.settings";
    public const string EJournalView = "ejournal.view";
    public const string EJournalExport = "ejournal.export";
    public const string CashShift = "cash.shift";
    public const string CashIn = "cash.in";
    public const string CashOut = "cash.out";
    public const string CashNoSale = "cash.no_sale";
    public const string CashCloseOther = "cash.close_other";
    public const string CashVarianceOverLimit = "cash.variance_over_limit";
    public const string ReadingsX = "readings.x";
    public const string ReadingsZ = "readings.z";
    public const string SuppliersView = "suppliers.view";
    public const string SuppliersManage = "suppliers.manage";
    public const string PurchasesManage = "purchases.manage";
    public const string SuppliersPay = "suppliers.pay";
    public const string ExpensesRecord = "expenses.record";
    public const string ExpensesVoid = "expenses.void";
    public const string ReportsView = "reports.view";
    public const string ReportsProfit = "reports.profit";
    public const string ReportsExport = "reports.export";
    public const string BirReports = "bir.reports";
    public const string ServicesSell = "services.sell";
    public const string ServicesVoid = "services.void";
    public const string ServicesManage = "services.manage";
    public const string FoodMenuAvailability = "food.menu_availability";
    public const string FoodSettingsEdit = "food.settings";
    public const string FoodOrders = "food.orders";
    public const string FoodCancelSent = "food.cancel_sent";
    public const string FoodSplitMerge = "food.split_merge";
    public const string SerialsManage = "serials.manage";
    public const string QuotesManage = "quotes.manage";
    public const string ReservationsManage = "reservations.manage";
    public const string ReservationsRefund = "reservations.refund";
    public const string JobsManage = "jobs.manage";
    public const string JobsReplace = "jobs.replace";
    public const string InstallmentsManage = "installments.manage";
    public const string SalesLastPiece = "sales.last_piece";
    public const string BackupExport = "backup.export";
    public const string BackupRestore = "backup.restore";

    /// <summary>Highest <see cref="PermissionDefinition.Since"/>. 1 = Sprint 02, 2 = Sprint 03 (catalog), 3 = Sprint 04 (inventory),
    /// 4 = Sprint 05 (selling), 5 = Sprint 05b (customers and utang), 6 = Sprint 06 (BIR controls), 7 = Sprint 07 (shifts, cash and readings),
    /// 8 = Sprint 08 (suppliers, expenses, reports), 9 = Sprint 08d (e-wallet, load and bills services),
    /// 10 = Sprint 08e (carinderia and restaurant), 11 = Sprint 09 (backup, restore and transfer),
    /// 12 = Sprint 08e Step 2 (open orders and kitchen tickets), 13 = Sprint 13 (stock transfers between stores),
    /// 14 = Sprint 14 (computers and gadgets), 15 = Sprint 21 (last-piece check).</summary>
    public const int CatalogVersion = 15;

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(UsersManage, "Add and edit users, reset PINs, disable users", Approvable: true),
        new(RolesManage, "Create roles and change their permissions", Approvable: true),
        new(BranchesManage, "Add, edit and close branches", Approvable: true),
        new(BusinessEdit, "Edit the business profile", Approvable: true),
        // Allowed while read-only, or a removed device could never be reconnected.
        new(BusinessLink, "Link this business to a cloud account", Approvable: false, ReadOnly: true),
        new(SettingsEdit, "Change security and device settings", Approvable: true),
        new(SecurityUnlockUser, "Unlock users locked out after wrong PINs", Approvable: true),
        new(AuditView, "View the audit log", Approvable: true, ReadOnly: true),
        new(CatalogManage, "Add and edit products, categories, brands, units and barcodes", Approvable: true, Since: 2),
        new(PricesManage, "Set and schedule prices, branch prices", Approvable: true, Since: 2),
        new(InventoryView, "View stock on hand and stock history", Approvable: false, ReadOnly: true, Since: 3),
        new(InventoryReceive, "Record deliveries and opening stock", Approvable: true, Since: 3),
        new(InventoryAdjust, "Adjust stock (damage, spoilage, found), open sacks, post counts, reverse documents", Approvable: true, Since: 3),
        new(InventoryCount, "Start stock counts and enter counted quantities", Approvable: true, Since: 3),
        new(InventoryCostsView, "See product costs and stock value", Approvable: false, ReadOnly: true, Since: 3),
        new(InventoryTransfer, "Send stock to another branch, cancel a transfer, settle missing goods", Approvable: true, Since: 13),
        new(SalesSell, "Sell at the till, hold and resume carts", Approvable: false, Since: 4),
        new(SalesDiscount, "Give line and sale discounts up to the cashier limit", Approvable: true, Since: 4),
        new(SalesDiscountOverLimit, "Give discounts above the cashier limit", Approvable: true, Since: 4),
        new(SalesPriceOverride, "Change a price at the till (products that allow it)", Approvable: true, Since: 4),
        new(SalesVoid, "Void a completed sale (same day)", Approvable: true, Since: 4),
        new(SalesReprint, "Reprint a receipt", Approvable: true, ReadOnly: true, Since: 4),
        new(SalesViewAll, "See other users' sales", Approvable: false, ReadOnly: true, Since: 4),
        new(CustomersView, "See customers, balances and statements", Approvable: false, ReadOnly: true, Since: 5),
        new(CustomersAdd, "Add a customer (name and phone, no credit limit)", Approvable: true, Since: 5),
        new(CustomersManage, "Edit customers, credit limits, terms and status", Approvable: true, Since: 5),
        new(CustomersCharge, "Charge sales to a customer's account within the limit", Approvable: true, Since: 5),
        new(CustomersCreditOverLimit, "Charge over the credit limit, to a blocked or past-due customer", Approvable: true, Since: 5),
        new(CustomersPayment, "Take customer payments on account", Approvable: true, Since: 5),
        new(CustomersPaymentVoid, "Void a customer payment (same day)", Approvable: true, Since: 5),
        new(CustomersAdjust, "Adjust a customer balance (opening balance, corrections)", Approvable: true, Since: 5),
        new(SalesReturn, "Take back items and refund (returns)", Approvable: true, Since: 6),
        new(SalesSpecialDiscount, "Give SC/PWD and other special discounts with the beneficiary's details", Approvable: true, Since: 6),
        new(BirSettings, "Enter the terminal's BIR registration details", Approvable: true, Since: 6),
        new(EJournalView, "View the e-journal and the special-discount register", Approvable: true, ReadOnly: true, Since: 6),
        new(EJournalExport, "Export the e-journal and the special-discount register", Approvable: true, ReadOnly: true, Since: 6),
        new(CashShift, "Open and close a shift (cash drawer) and count the cash", Approvable: true, Since: 7),
        new(CashIn, "Put cash into the drawer (change fund)", Approvable: true, Since: 7),
        new(CashOut, "Take cash out of the drawer (pickups, expenses)", Approvable: true, Since: 7),
        new(CashNoSale, "Open the cash drawer without a sale", Approvable: true, Since: 7),
        new(CashCloseOther, "Close a shift another cashier opened", Approvable: true, Since: 7),
        new(CashVarianceOverLimit, "Close a shift with over/short above the limit", Approvable: true, Since: 7),
        new(ReadingsX, "Print X-readings (shift report)", Approvable: true, ReadOnly: true, Since: 7),
        new(ReadingsZ, "Take the Z-reading (end of day)", Approvable: true, Since: 7),
        new(SuppliersView, "See suppliers and what the store owes them", Approvable: false, ReadOnly: true, Since: 8),
        new(SuppliersManage, "Add and edit suppliers", Approvable: true, Since: 8),
        new(PurchasesManage, "Create, send, receive and cancel purchase orders", Approvable: true, Since: 8),
        new(SuppliersPay, "Pay suppliers and adjust supplier balances", Approvable: true, Since: 8),
        new(ExpensesRecord, "Record expenses and categorise drawer expenses", Approvable: true, Since: 8),
        new(ExpensesVoid, "Void an expense", Approvable: true, Since: 8),
        new(ReportsView, "See sales, stock, cash, customer, supplier and expense reports", Approvable: true, ReadOnly: true, Since: 8),
        new(ReportsProfit, "See costs, profit and the owner's dashboard", Approvable: true, ReadOnly: true, Since: 8),
        new(ReportsExport, "Export reports (CSV)", Approvable: true, ReadOnly: true, Since: 8),
        new(BirReports, "BIR backend reports and the monthly sales export", Approvable: true, ReadOnly: true, Since: 8),
        new(ServicesSell, "Record e-wallet cash-in/out, bank transfer, load and bills payments", Approvable: true, Since: 9),
        new(ServicesVoid, "Void a service transaction (same day)", Approvable: true, Since: 9),
        new(ServicesManage, "Manage service wallets (top up, withdraw, reconcile), providers and fees", Approvable: true, Since: 9),
        new(FoodMenuAvailability, "Tick menu items available or sold out (Today's menu)", Approvable: true, Since: 10),
        new(FoodSettingsEdit, "Change food service settings: order types, add-ons and set meals, container charge", Approvable: true, Since: 10),
        new(BackupExport, "Save a backup file of this device and set up automatic backups", Approvable: true, ReadOnly: true, Since: 11),
        new(BackupRestore, "Restore a backup, move this device's data to another device, import products from a backup file", Approvable: false,
            ReadOnly: true, Since: 11),
        new(FoodOrders, "Open orders, add items and send them to the kitchen", Approvable: true, Since: 12),
        new(FoodCancelSent, "Cancel items already sent to the kitchen, cancel an order with sent items", Approvable: true, Since: 12),
        new(FoodSplitMerge, "Move items between open orders and merge orders", Approvable: true, Since: 12),
        new(SerialsManage, "Add or take out serial numbers by hand, check units sold without a scan", Approvable: true, Since: 14),
        new(QuotesManage, "Make quotations and PC builds", Approvable: true, Since: 14),
        new(ReservationsManage, "Take deposits, reservations and pre-orders", Approvable: true, Since: 14),
        new(ReservationsRefund, "Cancel a reservation: give back or keep the deposit", Approvable: true, Since: 14),
        new(JobsManage, "Open and update warranty claims and repairs", Approvable: true, Since: 14),
        new(JobsReplace, "Give a replacement unit or free parts under warranty", Approvable: true, Since: 14),
        new(InstallmentsManage, "Record what banks and lenders paid the store", Approvable: true, Since: 14),
        new(SalesLastPiece, "Sell an item that is out of stock or in another counter's sale (last-piece check)", Approvable: true, Since: 15),
    ];

    public static PermissionDefinition? Find(string key) => All.FirstOrDefault(p => p.Key == key);

    public static bool IsKnown(string key) => Find(key) is not null;
}

/// <summary>Seeded system roles. Their codes never change; Owner always has every permission.</summary>
public static class SystemRoles
{
    public const string Owner = "OWNER";
    public const string Admin = "ADMIN";
    public const string Manager = "MANAGER";
    public const string Cashier = "CASHIER";

    public static IReadOnlyList<(string Code, string Name, IReadOnlyList<string> Permissions)> Defaults { get; } =
    [
        (Owner, "Owner", Identity.Permissions.All.Select(p => p.Key).ToList()),
        (Admin, "Admin", Identity.Permissions.All.Select(p => p.Key).Where(k => k != Identity.Permissions.BusinessLink).ToList()),
        (Manager, "Manager",
        [
            Identity.Permissions.SecurityUnlockUser, Identity.Permissions.AuditView, Identity.Permissions.SettingsEdit,
            Identity.Permissions.CatalogManage, Identity.Permissions.PricesManage,
            Identity.Permissions.InventoryView, Identity.Permissions.InventoryReceive, Identity.Permissions.InventoryAdjust,
            Identity.Permissions.InventoryCount, Identity.Permissions.InventoryCostsView, Identity.Permissions.InventoryTransfer,
            Identity.Permissions.SalesSell, Identity.Permissions.SalesDiscount, Identity.Permissions.SalesDiscountOverLimit,
            Identity.Permissions.SalesPriceOverride, Identity.Permissions.SalesVoid, Identity.Permissions.SalesReprint,
            Identity.Permissions.SalesViewAll,
            Identity.Permissions.CustomersView, Identity.Permissions.CustomersAdd, Identity.Permissions.CustomersManage,
            Identity.Permissions.CustomersCharge, Identity.Permissions.CustomersCreditOverLimit, Identity.Permissions.CustomersPayment,
            Identity.Permissions.CustomersPaymentVoid, Identity.Permissions.CustomersAdjust,
            Identity.Permissions.SalesReturn, Identity.Permissions.SalesSpecialDiscount, Identity.Permissions.EJournalView,
            Identity.Permissions.EJournalExport,
            Identity.Permissions.CashShift, Identity.Permissions.CashIn, Identity.Permissions.CashOut, Identity.Permissions.CashNoSale,
            Identity.Permissions.CashCloseOther, Identity.Permissions.CashVarianceOverLimit, Identity.Permissions.ReadingsX,
            Identity.Permissions.ReadingsZ,
            Identity.Permissions.SuppliersView, Identity.Permissions.SuppliersManage, Identity.Permissions.PurchasesManage,
            Identity.Permissions.SuppliersPay, Identity.Permissions.ExpensesRecord, Identity.Permissions.ExpensesVoid,
            Identity.Permissions.ReportsView, Identity.Permissions.ReportsExport, Identity.Permissions.BirReports,
            Identity.Permissions.ServicesSell, Identity.Permissions.ServicesVoid, Identity.Permissions.ServicesManage,
            Identity.Permissions.FoodMenuAvailability, Identity.Permissions.FoodSettingsEdit,
            Identity.Permissions.FoodOrders, Identity.Permissions.FoodCancelSent, Identity.Permissions.FoodSplitMerge,
            Identity.Permissions.BackupExport,
            Identity.Permissions.SerialsManage, Identity.Permissions.QuotesManage, Identity.Permissions.ReservationsManage,
            Identity.Permissions.ReservationsRefund, Identity.Permissions.JobsManage, Identity.Permissions.JobsReplace,
            Identity.Permissions.InstallmentsManage, Identity.Permissions.SalesLastPiece,
        ]),
        (Cashier, "Cashier",
        [
            Identity.Permissions.InventoryView, Identity.Permissions.SalesSell, Identity.Permissions.SalesDiscount,
            Identity.Permissions.CustomersView, Identity.Permissions.CustomersAdd, Identity.Permissions.CustomersCharge,
            Identity.Permissions.CustomersPayment, Identity.Permissions.SalesSpecialDiscount,
            Identity.Permissions.CashShift, Identity.Permissions.CashIn, Identity.Permissions.ReadingsX,
            Identity.Permissions.SuppliersView, Identity.Permissions.ServicesSell, Identity.Permissions.FoodMenuAvailability,
            Identity.Permissions.FoodOrders, Identity.Permissions.FoodSplitMerge,
            Identity.Permissions.QuotesManage, Identity.Permissions.ReservationsManage, Identity.Permissions.JobsManage,
        ]),
    ];
}
