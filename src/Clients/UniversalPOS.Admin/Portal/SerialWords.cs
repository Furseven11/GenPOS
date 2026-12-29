using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Admin.Portal;

/// <summary>Units with a serial number in the owner's words, and where their page is.</summary>
internal static class SerialWords
{
    public static string State(SerialState state) => state switch
    {
        SerialState.InStock => "In stock",
        SerialState.SetAside => "Set aside",
        SerialState.Sold => "Sold",
        SerialState.Moved => "Sent to another branch",
        SerialState.Removed => "Taken out",
        SerialState.InService => "Here for repair",
        SerialState.Defective => "Bad unit",
        SerialState.AtSupplier => "At the supplier",
        _ => state.ToString(),
    };

    public static string Kind(PortalSerialUnit u) => u.Problem is not null ? "warning" : u.State switch
    {
        SerialState.InStock => "success",
        SerialState.Defective or SerialState.InService => "warning",
        _ => "neutral",
    };

    /// <summary>The first serial names the unit; it goes after the question mark because makers use any sign in it.</summary>
    public static string Href(PortalSerialUnit u) => $"serials/unit?store={u.StoreId}&item={u.ProductId}&sn={Uri.EscapeDataString(u.Serial)}";
}
