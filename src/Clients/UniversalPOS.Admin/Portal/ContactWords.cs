using Microsoft.AspNetCore.Components;
using UniversalPOS.Admin.Components;
using UniversalPOS.Application.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>Customers and suppliers share their pages; this says which of the two an address is about, and the words for their states.</summary>
internal static class ContactWords
{
    public static PortalContactKind Kind(NavigationManager nav) =>
        nav.ToBaseRelativePath(nav.Uri).Split('/', '?', '#')[0].Equals("suppliers", StringComparison.OrdinalIgnoreCase) ? PortalContactKind.Supplier : PortalContactKind.Customer;

    public static string Status(string status) => status == "Inactive" ? "Hidden" : status;

    public static string Badge(string status) => status switch { "Active" => "success", "Blocked" => "warning", _ => "neutral" };

    public static string Balance(decimal balance) => balance switch { 0 => "—", < 0 => Fmt.Peso(-balance) + " advance", _ => Fmt.Peso(balance) };
}
