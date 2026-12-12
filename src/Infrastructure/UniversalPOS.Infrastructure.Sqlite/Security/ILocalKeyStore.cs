using System.Collections.Concurrent;

namespace UniversalPOS.Infrastructure.Sqlite.Security;

/// <summary>
/// Device secret storage. The app implements this with MAUI <c>SecureStorage</c>
/// (Android Keystore / Windows DPAPI); tests use <see cref="InMemoryLocalKeyStore"/>.
/// </summary>
public interface ILocalKeyStore
{
    Task<string?> GetAsync(string name, CancellationToken cancellationToken = default);

    Task SetAsync(string name, string value, CancellationToken cancellationToken = default);
}

public sealed class InMemoryLocalKeyStore : ILocalKeyStore
{
    private readonly ConcurrentDictionary<string, string> _values = new();

    public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) =>
        Task.FromResult(_values.TryGetValue(name, out var v) ? v : null);

    public Task SetAsync(string name, string value, CancellationToken cancellationToken = default)
    {
        _values[name] = value;
        return Task.CompletedTask;
    }
}
