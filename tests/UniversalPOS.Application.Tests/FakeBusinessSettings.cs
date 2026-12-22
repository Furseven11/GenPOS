using System.Text.Json;
using UniversalPOS.Application.Abstractions.Persistence;

namespace UniversalPOS.Application.Tests;

/// <summary>Business settings kept as JSON, like the real table, so a setting that doesn't survive JSON fails here too.</summary>
internal sealed partial class FakeStore : IBusinessSettingsStore
{
    public Dictionary<string, string> BusinessSettings { get; } = [];

    Task<T?> IBusinessSettingsStore.GetAsync<T>(Guid tenantId, string key, CancellationToken cancellationToken)
        where T : class =>
        Task.FromResult(BusinessSettings.TryGetValue(key, out var json) ? JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web) : null);

    Task IBusinessSettingsStore.SaveAsync<T>(Guid tenantId, string key, T value, Guid? changedBy, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
        Stage(() => BusinessSettings[key] = json);
        return Task.CompletedTask;
    }
}
