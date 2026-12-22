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

    public static IReadOnlyList<string> All { get; } = [Food, EServices, Credit, Suppliers, Import, Central];

    public static string Describe(string feature) => feature switch
    {
        Food => "Carinderia",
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
    DateTimeOffset IssuedAt)
{
    public const int NoticeDays = 7;

    public DateTimeOffset? SalesStopAt => EndsAt?.AddDays(GraceDays);

    public bool Includes(string feature) => Features.Contains(PlanFeatures.Everything) || Features.Contains(feature);

    public bool Allows(string permission) => PlanFeatures.Of(permission) is not { } feature || Includes(feature);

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
