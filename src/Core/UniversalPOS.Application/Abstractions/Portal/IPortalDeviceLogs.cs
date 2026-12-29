using UniversalPOS.Application.Portal;

namespace UniversalPOS.Application.Abstractions.Portal;

/// <summary>One line of a counter's log, or a sale it uploaded (action <c>sale.completed</c>).</summary>
public sealed record PortalLogLine(Guid Id, DateTimeOffset OccurredAt, long Sequence, Guid StoreId, Guid DeviceId, Guid? UserId, string Action, string Kind,
    bool NeedsLook, string EntityType, Guid EntityId, IReadOnlyDictionary<string, string> Facts, IReadOnlyDictionary<string, string> Before);

/// <summary>Read side of the devices' logs, always for one business.</summary>
public interface IPortalDeviceLogs
{
    /// <summary>The newest <paramref name="max"/> lines of the filter, newest first; the filter's page is the caller's business.</summary>
    Task<IReadOnlyList<PortalLogLine>> ListAsync(Guid tenantId, PortalLogFilter filter, int max, CancellationToken cancellationToken = default);

    /// <summary>Names of products, customers and suppliers, also of deleted ones.</summary>
    Task<IReadOnlyDictionary<Guid, string>> NamesAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);
}
