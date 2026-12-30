using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Domain.Licensing;

/// <summary>Feature names a plan can include (server table <c>platform.plans</c>). Never rename one once released.</summary>
public static class PlanFeatures
{
    /// <summary>Every feature, also ones added later.</summary>
    public const string Everything = "*";

    public const string Food = "food";
    public const string EServices = "eservices";
    public const string Credit = "credit";
    public const string Suppliers = "suppliers";
    public const string Import = "import";

    /// <summary>Changing products, prices and staff on the portal.</summary>
    public const string Central = "central";

    /// <summary>Grocery, sari-sari and agrivet selling. In every plan unless the account had it taken out (Sprint 12).</summary>
    public const string Store = "store";

    /// <summary>Fast food and café: fast order, ready list, menu board (Sprint 12).</summary>
    public const string FastFood = "fastfood";

    /// <summary>Recipes and ingredient stock (Sprint 12).</summary>
    public const string Recipes = "recipes";

    /// <summary>Computers and gadgets: serials, warranty, quotations, deposits, installments, repairs (Sprint 14).</summary>
    public const string Gadgets = "gadgets";

    public static IReadOnlyList<string> All { get; } = [Store, Food, FastFood, Gadgets, Recipes, EServices, Credit, Suppliers, Import, Central];

    /// <summary>The ones the portal switches per store (Stores and modules).</summary>
    public static IReadOnlyList<string> StoreModules { get; } = [Store, Food, FastFood, Gadgets, EServices, Recipes];

    /// <summary>Kinds of selling: a store keeps at least one of these.</summary>
    public static IReadOnlyList<string> SellingModules { get; } = [Store, Food, FastFood, Gadgets];

    /// <summary>
    /// The ones the provider can switch off for all clients at once (Sprint 17). Never a kind of selling: a client who has only
    /// that one could not sell at all.
    /// </summary>
    public static IReadOnlyList<string> Stoppable { get; } = All.Except(SellingModules).ToList();

    public static string Describe(string feature) => feature switch
    {
        Store => "Grocery and store selling",
        Food => "Carinderia",
        FastFood => "Fast food and café",
        Gadgets => "Computers and gadgets",
        Recipes => "Recipes and ingredients",
        EServices => "E-wallet, load and bills",
        Credit => "Utang (customer credit)",
        Suppliers => "Suppliers and payables",
        Import => "Product import",
        Central => "Central management on the portal",
        _ => feature,
    };

    /// <summary>
    /// The feature a right belongs to, or null when every plan has it. Viewing, and collecting or voiding what already
    /// exists, stays open in every plan: records made before never become unreachable.
    /// </summary>
    public static string? Of(string permission) => permission switch
    {
        Permissions.FoodMenuAvailability or Permissions.FoodSettingsEdit or Permissions.FoodOrders or Permissions.FoodSplitMerge => Food,
        Permissions.ServicesSell or Permissions.ServicesManage => EServices,
        Permissions.CustomersCharge or Permissions.CustomersCreditOverLimit or Permissions.CustomersAdjust => Credit,
        Permissions.SuppliersManage or Permissions.PurchasesManage or Permissions.SuppliersPay => Suppliers,
        _ => null,
    };
}

public enum LicenceStage
{
    /// <summary>No end date, or it is still far away.</summary>
    Active,

    /// <summary>Ends within <see cref="DeviceLicence.NoticeDays"/>.</summary>
    EndingSoon,

    /// <summary>Ended; selling still works for the grace days.</summary>
    Grace,

    /// <summary>No new sales. Everything stays viewable and exportable, and uploads go on.</summary>
    NoNewSales,
}

/// <summary>
/// What the business's plan allows on this device, as signed by the server (docs/SPRINT-11.md §4). A device that was never
/// linked has none, and nothing is limited there.
/// </summary>
/// <param name="Off">Modules taken out of the account although the plan would have them (Sprint 12).</param>
/// <param name="StoreOff">Modules the owner switched off for this device's store on the portal (Sprint 12).</param>
/// <param name="ModuleEnds">Modules the account has only until a date (Sprint 12).</param>
/// <param name="StoreOn">Modules the owner chose for this device's store on the portal (Sprint 43): a counter that was never asked starts with them.</param>
public sealed record DeviceLicence(
    Guid DeviceId,
    Guid TenantId,
    string PlanCode,
    string PlanName,
    IReadOnlyList<string> Features,
    int? MaxStores,
    int? MaxDevices,
    bool Suspended,
    DateTimeOffset? EndsAt,
    int GraceDays,
    DateTimeOffset IssuedAt,
    IReadOnlyList<string>? Off = null,
    IReadOnlyList<string>? StoreOff = null,
    IReadOnlyDictionary<string, DateTimeOffset>? ModuleEnds = null,
    IReadOnlyList<string>? StoreOn = null)
{
    public const int NoticeDays = 7;

    public DateTimeOffset? SalesStopAt => EndsAt?.AddDays(GraceDays);

    /// <summary>
    /// Bought and switched on for this store. Selling as a store is in every plan: a licence from before modules existed says
    /// nothing about it, and that must never switch off Sell.
    /// </summary>
    public bool Includes(string feature) => Bought(feature) && !IsOffForStore(feature);

    /// <summary>Part of the plan or added to the account, whether or not this store has it switched on.</summary>
    public bool Bought(string feature) =>
        Off?.Contains(feature) != true
        && (feature == PlanFeatures.Store || Features.Contains(PlanFeatures.Everything) || Features.Contains(feature));

    /// <summary>Switched off for this device's store on the portal.</summary>
    public bool IsOffForStore(string feature) => StoreOff?.Contains(feature) == true;

    /// <summary>The licence as it is at <paramref name="now"/>: modules added until a date that has passed are gone, also offline.</summary>
    public DeviceLicence At(DateTimeOffset now)
    {
        var ended = ModuleEnds?.Where(m => m.Value <= now).Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
        return ended is not { Count: > 0 } ? this : this with
        {
            Features = Features.Where(f => !ended.Contains(f)).ToList(),
            ModuleEnds = ModuleEnds!.Where(m => !ended.Contains(m.Key)).ToDictionary(m => m.Key, m => m.Value),
        };
    }

    public bool Allows(string permission) => PlanFeatures.Of(permission) is not { } feature || Includes(feature)
        // Sold-out ticks and the food settings serve both kinds of food selling.
        || (permission is Permissions.FoodMenuAvailability or Permissions.FoodSettingsEdit && Includes(PlanFeatures.FastFood));

    public LicenceStage StageAt(DateTimeOffset now) => this switch
    {
        { Suspended: true } => LicenceStage.NoNewSales,
        { EndsAt: null } => LicenceStage.Active,
        _ when now >= SalesStopAt => LicenceStage.NoNewSales,
        _ when now >= EndsAt => LicenceStage.Grace,
        _ when now >= EndsAt.Value.AddDays(-NoticeDays) => LicenceStage.EndingSoon,
        _ => LicenceStage.Active,
    };
}
