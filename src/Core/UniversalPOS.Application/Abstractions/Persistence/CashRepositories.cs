using UniversalPOS.Domain.Cash;

namespace UniversalPOS.Application.Abstractions.Persistence;

public interface ICashRepository
{
    /// <summary>Tracked; the terminal's open shift (also one staged in the current unit of work).</summary>
    Task<CashSession?> GetOpenAsync(Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>Tracked.</summary>
    Task<CashSession?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Tracked; closed shifts of the terminal that no Z-reading covers yet, oldest first.</summary>
    Task<IReadOnlyList<CashSession>> ListUnreportedAsync(Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>Shifts of the terminal opened in the period, newest first.</summary>
    Task<IReadOnlyList<CashSession>> ListAsync(Guid deviceId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    /// <summary>Movements of the shifts, oldest first (also ones staged in the current unit of work).</summary>
    Task<IReadOnlyList<CashMovement>> ListMovementsAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken = default);

    /// <summary>Tracked.</summary>
    Task<CashMovement?> GetMovementAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The store's "expense" cash outs in the period (Sprint 07 cash outs and drawer expenses), oldest first.</summary>
    Task<IReadOnlyList<CashMovement>> ListExpenseOutsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    void Add(CashSession session);

    void Add(CashMovement movement);
}

public interface IReadingRepository
{
    Task<Reading?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The terminal's newest Z-reading.</summary>
    Task<Reading?> GetLastZAsync(Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>The X-reading stored when the shift was closed.</summary>
    Task<Reading?> GetForSessionAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Readings of the terminal created in the period, newest first.</summary>
    Task<IReadOnlyList<Reading>> ListAsync(Guid deviceId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    void Add(Reading reading);
}

/// <summary>Drawer and shift settings as versioned rows of <c>business_settings</c> (key "cash").</summary>
public interface ICashSettingsRepository
{
    Task<CashSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task SaveAsync(Guid tenantId, CashSettings settings, Guid? changedBy, CancellationToken cancellationToken = default);
}
