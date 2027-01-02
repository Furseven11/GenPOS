namespace UniversalPOS.Admin.Portal;

/// <summary>
/// Names of the portal's cookies. Over HTTPS they start with "__Host-": a browser then takes them only from this exact address, so another site of the same
/// domain (the customers' ordering page, the company website) can't set one. Such a cookie needs Secure, Path=/ and no Domain.
/// </summary>
internal static class PortalCookies
{
    public static string Name(string name, bool https) => https ? "__Host-" + name : name;
}
