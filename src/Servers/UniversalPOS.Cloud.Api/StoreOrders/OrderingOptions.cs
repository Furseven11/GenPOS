namespace UniversalPOS.Cloud.Api.StoreOrders;

/// <summary><c>Ordering</c>: the customers' address of QR orders and its CAPTCHA (docs/SPRINT-48.md). Without all of it nobody can order.</summary>
public sealed class OrderingOptions
{
    public const string Section = "Ordering";

    /// <summary>The name alone: "order.fourseventechnology.com".</summary>
    public string Host { get; set; } = string.Empty;

    public TurnstileKeys Turnstile { get; set; } = new();

    /// <summary>How long a poster and its branches are remembered for looking around. Sending an order always asks the database.</summary>
    public int CopySeconds { get; set; } = 10;

    public bool IsReady => Host.Length > 0 && Turnstile.SiteKey.Length > 0 && Turnstile.SecretKey.Length > 0;
}

public sealed class TurnstileKeys
{
    public string SiteKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
}
