using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Cash;

namespace UniversalPOS.Application.Tests;

/// <summary>Shifts, drawer movements, readings and cash settings of the fake store.</summary>
internal sealed partial class FakeStore : ICashRepository, IReadingRepository, ICashSettingsRepository
{
    private readonly List<CashSession> _pendingSessions = [];
    private readonly List<CashMovement> _pendingMovements = [];

    public List<CashSession> CashSessions { get; } = [];
    public List<CashMovement> CashMovements { get; } = [];
    public List<Reading> Readings { get; } = [];

    /// <summary>
    /// The fake's cash settings. Tests written before Sprint 07 sell without a shift, so the fake starts with "shift not
    /// required"; the cash tests switch to <see cref="CashSettings.Default"/> (shift required).
    /// </summary>
    public CashSettings CashSettingsValue { get; set; } = CashSettings.Default with { ShiftRequired = false };

    partial void ClearCashPending()
    {
        _pendingSessions.Clear();
        _pendingMovements.Clear();
    }

    public Task<CashSession?> GetOpenAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(CashSessions.Concat(_pendingSessions).FirstOrDefault(s => s.DeviceId == deviceId && s.IsOpen));

    Task<CashSession?> ICashRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(CashSessions.Concat(_pendingSessions).FirstOrDefault(s => s.Id == id));

    public Task<IReadOnlyList<CashSession>> ListUnreportedAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CashSession>>(CashSessions.Where(s => s.DeviceId == deviceId && !s.IsOpen && s.ZReadingId is null)
            .OrderBy(s => s.Number).ToList());

    Task<IReadOnlyList<CashSession>> ICashRepository.ListAsync(Guid deviceId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CashSession>>(CashSessions.Where(s => s.DeviceId == deviceId && s.OpenedAt >= fromUtc && s.OpenedAt < toUtc)
            .OrderByDescending(s => s.Number).ToList());

    public Task<IReadOnlyList<CashMovement>> ListMovementsAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CashMovement>>(CashMovements.Concat(_pendingMovements).Where(m => sessionIds.Contains(m.SessionId)).ToList());

    public void Add(CashSession session)
    {
        _pendingSessions.Add(session);
        Stage(() => CashSessions.Add(session));
    }

    public void Add(CashMovement movement)
    {
        _pendingMovements.Add(movement);
        Stage(() => CashMovements.Add(movement));
    }

    Task<Reading?> IReadingRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Readings.FirstOrDefault(r => r.Id == id));

    public Task<Reading?> GetLastZAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Readings.Where(r => r.DeviceId == deviceId && r.Type == ReadingType.Z).MaxBy(r => r.ZCounter));

    public Task<Reading?> GetForSessionAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Readings.FirstOrDefault(r => r.SessionId == sessionId));

    Task<IReadOnlyList<Reading>> IReadingRepository.ListAsync(Guid deviceId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Reading>>(Readings.Where(r => r.DeviceId == deviceId && r.CreatedAt >= fromUtc && r.CreatedAt < toUtc)
            .OrderByDescending(r => r.CreatedAt).ToList());

    public void Add(Reading reading) => Stage(() => Readings.Add(reading));

    Task<CashSettings> ICashSettingsRepository.GetAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(CashSettingsValue);

    public Task SaveAsync(Guid tenantId, CashSettings settings, Guid? changedBy, CancellationToken cancellationToken = default)
    {
        Stage(() => CashSettingsValue = settings);
        return Task.CompletedTask;
    }
}
