namespace UniversalPOS.Application.Abstractions.Persistence;

/// <summary>Versioned business settings kept as JSON in <c>business_settings</c>: every save is a new row, the latest one counts.</summary>
public interface IBusinessSettingsStore
{
    /// <summary>The setting in force, also one staged in the current unit of work; null when it was never saved.</summary>
    Task<T?> GetAsync<T>(Guid tenantId, string key, CancellationToken cancellationToken = default)
        where T : class;

    Task SaveAsync<T>(Guid tenantId, string key, T value, Guid? changedBy, CancellationToken cancellationToken = default)
        where T : class;
}
