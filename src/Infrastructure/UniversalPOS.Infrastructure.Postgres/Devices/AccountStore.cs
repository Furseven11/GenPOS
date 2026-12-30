using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Infrastructure.Postgres.Devices;

internal sealed class AccountStore(CloudDbContext db) : IAccountStore
{
    public Task<AccountInfo?> ForTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        FirstAsync(db.Accounts.Where(a => a.TenantId == tenantId), cancellationToken);

    public Task<AccountInfo?> GetAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        FirstAsync(db.Accounts.Where(a => a.Id == accountId), cancellationToken);

    public async Task<StartAccountResult> StartAsync(Guid accountId, Guid tenantId, string? hardwareHash, DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        (await db.Database.SqlQuery<string>($"SELECT platform.start_account({accountId}, {tenantId}, {hardwareHash}, {now}) AS \"Value\"")
            .ToListAsync(cancellationToken)).Single() switch
        {
            "started" => StartAccountResult.Started,
            "suspended" => StartAccountResult.Suspended,
            "used" => StartAccountResult.AlreadyStarted,
            "device_unknown" => StartAccountResult.DeviceUnknown,
            "device_had_trial" => StartAccountResult.DeviceHadTrial,
            _ => StartAccountResult.NotFound,
        };

    public async Task<IReadOnlyList<PlanInfo>> PlansAsync(CancellationToken cancellationToken = default) =>
        (await db.Plans.AsNoTracking().OrderBy(p => p.Code).ToListAsync(cancellationToken)).ConvertAll(Map);

    public Task<int> CountDevicesAsync(Guid tenantId, Guid? except, CancellationToken cancellationToken = default) =>
        db.DeviceCredentials.CountAsync(c => c.TenantId == tenantId && c.Status == DeviceCredentialStatus.Active && c.DeviceId != except,
            cancellationToken);

    public async Task CreateAsync(Guid accountId, string planCode, string? ownerEmail, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        db.Accounts.Add(new CloudAccountRecord { Id = accountId, PlanCode = planCode, OwnerEmail = ownerEmail?.ToLowerInvariant(), CreatedAt = now });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<StoreModuleOff>> StoreModulesOffAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.StoreModules.AsNoTracking().Where(m => m.TenantId == tenantId && !m.Enabled).OrderBy(m => m.Module)
            .Select(m => new StoreModuleOff(m.BranchId, m.Module)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> StoreModulesOnAsync(Guid tenantId, Guid branchId, CancellationToken cancellationToken = default) =>
        await db.StoreModules.AsNoTracking().Where(m => m.TenantId == tenantId && m.BranchId == branchId && m.Enabled).OrderBy(m => m.Module)
            .Select(m => m.Module).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, BusinessArea>> StoreServicesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.StoreServices.AsNoTracking().Where(s => s.TenantId == tenantId).ToDictionaryAsync(s => s.BranchId, s => s.Areas, cancellationToken);

    public async Task SetStoreModulesAsync(Guid tenantId, Guid branchId, IReadOnlyDictionary<string, bool> modules, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var rows = await db.StoreModules.Where(m => m.TenantId == tenantId && m.BranchId == branchId).ToDictionaryAsync(m => m.Module, cancellationToken);
        foreach (var (module, on) in modules)
        {
            if (rows.TryGetValue(module, out var row))
            {
                (row.Enabled, row.UpdatedAt) = (on, row.Enabled == on ? row.UpdatedAt : now);
            }
            else if (!on)
            {
                db.StoreModules.Add(new CloudStoreModuleRecord { TenantId = tenantId, BranchId = branchId, Module = module, Enabled = false, UpdatedAt = now });
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<AccountInfo?> FirstAsync(IQueryable<CloudAccountRecord> accounts, CancellationToken ct)
    {
        var row = await (from a in accounts.AsNoTracking()
                         join p in db.Plans.AsNoTracking() on a.PlanCode equals p.Code
                         select new { a, p }).FirstOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }

        var modules = await db.AccountModules.AsNoTracking().Where(m => m.AccountId == row.a.Id).OrderBy(m => m.Module)
            .Select(m => new AccountModule(m.Module, m.Included, m.EndsAt)).ToListAsync(ct);
        var stopped = await db.StoppedFeatures.AsNoTracking().OrderBy(f => f.Module).Select(f => f.Module).ToListAsync(ct);
        return Map(row.a, row.p) with { Modules = modules, StoppedForAll = stopped };
    }

    internal static AccountInfo Map(CloudAccountRecord a, CloudPlanRecord p) =>
        new(a.Id, a.TenantId, Map(p) with { MaxStores = a.MaxStores ?? p.MaxStores, MaxDevices = a.MaxDevices ?? p.MaxDevices }, a.Status != "Active", a.OwnerEmail, a.CreatedAt, a.StartedAt, a.EndsAt);

    internal static PlanInfo Map(CloudPlanRecord p) =>
        new(p.Code, p.Name, p.MaxStores, p.MaxDevices, p.Features, p.DurationDays, p.GraceDays, p.IsTrial);
}
