using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.EServices;

namespace UniversalPOS.Application.Tests;

/// <summary>E-wallet, load and bills services of the fake store (Sprint 08d).</summary>
internal sealed partial class FakeStore : IServiceTransactionRepository, IServiceWalletRepository, IServiceSettingsRepository
{
    private readonly List<ServiceTransaction> _pendingServices = [];
    private readonly List<ServiceWallet> _pendingWallets = [];

    public List<ServiceTransaction> ServiceTransactions { get; } = [];
    public List<ServiceWallet> ServiceWallets { get; } = [];
    public List<ServiceWalletEntry> ServiceWalletEntries { get; } = [];
    public ServiceSettings ServiceSettingsValue { get; set; } = ServiceSettings.Default;

    partial void ClearEServicesPending()
    {
        _pendingServices.Clear();
        _pendingWallets.Clear();
    }

    Task<ServiceTransaction?> IServiceTransactionRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(ServiceTransactions.Concat(_pendingServices).FirstOrDefault(t => t.Id == id));

    Task<IReadOnlyList<ServiceTransaction>> IServiceTransactionRepository.ListAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ServiceTransaction>>(ServiceTransactions
            .Where(t => t.BranchId == branchId && t.OccurredAt >= fromUtc && t.OccurredAt < toUtc)
            .OrderByDescending(t => t.OccurredAt).ToList());

    public void Add(ServiceTransaction transaction)
    {
        _pendingServices.Add(transaction);
        Stage(() => ServiceTransactions.Add(transaction));
    }

    Task<ServiceWallet?> IServiceWalletRepository.GetAsync(Guid branchId, string code, CancellationToken cancellationToken) =>
        Task.FromResult(ServiceWallets.Concat(_pendingWallets)
            .FirstOrDefault(w => w.BranchId == branchId && string.Equals(w.Code, code, StringComparison.OrdinalIgnoreCase)));

    Task<IReadOnlyList<ServiceWallet>> IServiceWalletRepository.ListAsync(Guid branchId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ServiceWallet>>(ServiceWallets.Where(w => w.BranchId == branchId).ToList());

    Task<IReadOnlyList<ServiceWalletEntry>> IServiceWalletRepository.ListEntriesAsync(Guid walletId, int take, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ServiceWalletEntry>>(ServiceWalletEntries.Where(e => e.WalletId == walletId)
            .OrderByDescending(e => e.OccurredAt).Take(take).ToList());

    public void Add(ServiceWallet wallet)
    {
        _pendingWallets.Add(wallet);
        Stage(() => ServiceWallets.Add(wallet));
    }

    public void Add(ServiceWalletEntry entry) => Stage(() => ServiceWalletEntries.Add(entry));

    Task<ServiceSettings> IServiceSettingsRepository.GetAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(ServiceSettingsValue);

    Task IServiceSettingsRepository.SaveAsync(Guid tenantId, ServiceSettings settings, Guid? changedBy, CancellationToken cancellationToken)
    {
        Stage(() => ServiceSettingsValue = settings);
        return Task.CompletedTask;
    }
}
