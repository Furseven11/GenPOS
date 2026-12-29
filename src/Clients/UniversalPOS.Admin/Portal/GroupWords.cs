using Microsoft.AspNetCore.Components;
using UniversalPOS.Application.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>Categories and brands share their pages; this says which of the two an address is about.</summary>
internal static class GroupWords
{
    public static PortalGroupKind Kind(NavigationManager nav) =>
        nav.ToBaseRelativePath(nav.Uri).Split('/', '?', '#')[0].Equals("brands", StringComparison.OrdinalIgnoreCase) ? PortalGroupKind.Brand : PortalGroupKind.Category;

    public static string Base(PortalGroupKind kind) => kind == PortalGroupKind.Brand ? "brands" : "categories";

    public static string One(PortalGroupKind kind) => kind == PortalGroupKind.Brand ? "brand" : "category";

    public static string Title(PortalGroupKind kind) => kind == PortalGroupKind.Brand ? "Brands" : "Categories";

    public static string Products(int count) => count == 1 ? "1 product" : Components.Fmt.Count(count) + " products";
}
