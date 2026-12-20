using UniversalPOS.Domain.EServices;

namespace UniversalPOS.Application.Abstractions.Persistence;

public interface IServiceTransactionRepository
{
    /// <summary>Tracked.</summary>
    Task<ServiceTransaction?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The store's services done in the UTC period, newest first.</summary>
    Task<IReadOnlyList<ServiceTransaction>> ListAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    void Add(ServiceTransaction transaction);
}

public interface IServiceWalletRepository
{
    /// <summary>Tracked; also one staged in the current unit of work.</summary>
    Task<ServiceWallet?> GetAsync(Guid branchId, string code, CancellationToken cancellationToken = default);

    /// <summary>The store's wallets that have a balance row.</summary>
    Task<IReadOnlyList<ServiceWallet>> ListAsync(Guid branchId, CancellationToken cancellationToken = default);

    /// <summary>The wallet's latest ledger lines, newest first.</summary>
    Task<IReadOnlyList<ServiceWalletEntry>> ListEntriesAsync(Guid walletId, int take, CancellationToken cancellationToken = default);

    void Add(ServiceWallet wallet);

    void Add(ServiceWalletEntry entry);
}

public interface IServiceSettingsRepository
{
    Task<ServiceSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task SaveAsync(Guid tenantId, ServiceSettings settings, Guid? changedBy, CancellationToken cancellationToken = default);
}
