using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Admin.Portal;

/// <summary>The icon of a module, from the owner's icon set.</summary>
public static class ModuleIcon
{
    public static string Of(string module) => module switch
    {
        PlanFeatures.Store => "sell",
        PlanFeatures.Food => "carinderia",
        PlanFeatures.FastFood => "drinks",
        PlanFeatures.Gadgets => "computer",
        PlanFeatures.EServices => "ewallet",
        PlanFeatures.Credit => "utang",
        PlanFeatures.Suppliers => "suppliers",
        PlanFeatures.Recipes => "carinderia",
        _ => "check",
    };
}
