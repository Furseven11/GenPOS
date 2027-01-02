namespace UniversalPOS.Admin.Portal;

/// <summary>The customers' own address for QR orders, such as order.fourseventechnology.com: never the portal's.</summary>
public sealed class OrderAddress(string? host, bool hasRobotCheck)
{
    public string Host { get; } = host?.Trim().ToLowerInvariant() ?? string.Empty;

    /// <summary>The address and the robot check are set up on the server.</summary>
    public bool IsReady => Host.Length > 0 && hasRobotCheck;

    public string Link(string code) => $"https://{Host}/s/{code}";
}
