using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Admin.Portal;

/// <summary>Which service a page stands in (docs/SPRINT-39.md). The layout works it out from the address and hands it to every page.</summary>
/// <param name="Service">null: the page is about the whole business.</param>
/// <param name="Services">What the business sells, in the app's order.</param>
public sealed record ServiceHere(BusinessArea? Service, IReadOnlyList<BusinessArea> Services)
{
    public static readonly ServiceHere Whole = new(null, []);

    /// <summary>With one service nothing is told apart: no names, no extra boxes.</summary>
    public bool Many => Services.Count > 1;

    /// <summary>In one of several services, so the page says which.</summary>
    public bool InOne => Many && Service is not null;

    /// <summary>The service whose forms are shown: the open one, or the only one of the business.</summary>
    public BusinessArea? Only => Service ?? (Services.Count == 1 ? Services[0] : null);

    public string Name => Service is { } s ? BusinessAreas.Title(s) : string.Empty;

    public IEnumerable<BusinessArea> Others => Services.Where(s => s != Service);

    /// <summary>An address inside the portal that stays in this service.</summary>
    public string To(string href) => InOne ? In(href, Service!.Value) : href;

    public static string In(string href, BusinessArea service)
    {
        ArgumentNullException.ThrowIfNull(href);
        var parts = href.Split('#', 2);
        return parts[0] + (parts[0].Contains('?', StringComparison.Ordinal) ? "&" : "?") + "service=" + PortalServices.Key(service) + (parts.Length > 1 ? "#" + parts[1] : string.Empty);
    }

    /// <summary>"Store, Fast food &amp; café": the other services in a list of them; empty when there are none.</summary>
    public string Also(BusinessArea areas) => string.Join(", ", Others.Where(s => (areas & s) != 0).Select(BusinessAreas.Title));
}
