using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Abstractions.Portal;

/// <param name="Left">Base units that may still be on the shelf (an estimate, docs/SPRINT-51.md).</param>
public sealed record PortalExpiry(Guid Id, Guid ProductId, string Sku, string Name, string? Unit, BusinessArea Service, DateOnly ExpiresOn, decimal Left);

/// <param name="Undated">In stock without a date.</param>
public sealed record PortalItemExpiries(IReadOnlyList<PortalExpiry> Rows, decimal Undated);

/// <summary>Expiration dates on the portal (docs/SPRINT-51.md). Always scoped to one business.</summary>
public interface IPortalExpiryStore
{
    /// <summary>What is left of everything that expires on or before <paramref name="until"/>, oldest date first.</summary>
    Task<IReadOnlyList<PortalExpiry>> SoonAsync(Guid tenantId, Guid storeId, DateOnly until, DateTimeOffset now, TimeZoneInfo zone, CancellationToken cancellationToken = default);

    Task<PortalItemExpiries> OfItemAsync(Guid tenantId, Guid storeId, Guid productId, BusinessArea service, DateTimeOffset now, TimeZoneInfo zone,
        CancellationToken cancellationToken = default);

    /// <summary>An open date of this branch, or null.</summary>
    Task<PortalExpiry?> OpenAsync(Guid tenantId, Guid storeId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>Gives a date to goods already in stock, unless fewer than <paramref name="quantity"/> have none.</summary>
    /// <returns>How many had no date; nothing was saved when that is less than the quantity.</returns>
    Task<decimal> AddAsync(Guid tenantId, Guid storeId, Guid productId, BusinessArea service, DateOnly expiresOn, decimal quantity, DateTimeOffset now, TimeZoneInfo zone,
        CancellationToken cancellationToken = default);

    Task CloseAsync(Guid tenantId, Guid storeId, Guid id, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<int> DaysAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default);

    Task SetDaysAsync(Guid tenantId, Guid storeId, int days, DateTimeOffset now, CancellationToken cancellationToken = default);
}
