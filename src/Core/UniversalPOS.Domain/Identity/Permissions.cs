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

    /// <summary>Highest <see cref="PermissionDefinition.Since"/>. 1 = Sprint 02, 2 = Sprint 03 (catalog), 3 = Sprint 04 (inventory).</summary>
    public const int CatalogVersion = 3;

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(UsersManage, "Add and edit users, reset PINs, disable users", Approvable: true),
        new(RolesManage, "Create roles and change their permissions", Approvable: true),
        new(BranchesManage, "Add, edit and close stores", Approvable: true),
        new(BusinessEdit, "Edit the business profile", Approvable: true),
        new(BusinessLink, "Link this business to a cloud account", Approvable: false),
        new(SettingsEdit, "Change security and device settings", Approvable: true),
        new(SecurityUnlockUser, "Unlock users locked out after wrong PINs", Approvable: true),
        new(AuditView, "View the audit log", Approvable: true, ReadOnly: true),
        new(CatalogManage, "Add and edit products, categories, brands, units and barcodes", Approvable: true, Since: 2),
        new(PricesManage, "Set and schedule prices, store prices", Approvable: true, Since: 2),
        new(InventoryView, "View stock on hand and stock history", Approvable: false, ReadOnly: true, Since: 3),
        new(InventoryReceive, "Record deliveries and opening stock", Approvable: true, Since: 3),
        new(InventoryAdjust, "Adjust stock (damage, spoilage, found), open sacks, post counts, reverse documents", Approvable: true, Since: 3),
        new(InventoryCount, "Start stock counts and enter counted quantities", Approvable: true, Since: 3),
        new(InventoryCostsView, "See product costs and stock value", Approvable: false, ReadOnly: true, Since: 3),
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
            Identity.Permissions.InventoryCount, Identity.Permissions.InventoryCostsView,
        ]),
        (Cashier, "Cashier", [Identity.Permissions.InventoryView]),
    ];
}
