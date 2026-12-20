namespace UniversalPOS.Application.Abstractions;

/// <summary>Current UTC time. Never read <see cref="DateTimeOffset.UtcNow"/> directly in business code.</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
