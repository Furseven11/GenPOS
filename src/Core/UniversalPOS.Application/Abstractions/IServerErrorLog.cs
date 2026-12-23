namespace UniversalPOS.Application.Abstractions;

/// <summary>Tells the provider which page or request failed for which client (Sprint 17), without the message or any value.</summary>
public interface IServerErrorLog
{
    Task WriteAsync(string source, Guid? tenantId, string place, string kind, CancellationToken cancellationToken = default);
}
