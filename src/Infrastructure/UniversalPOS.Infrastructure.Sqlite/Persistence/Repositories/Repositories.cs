using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class TenantRepository(LocalDbContext db) : ITenantRepository
{
    public Task<bool> AnyAsync(CancellationToken cancellationToken = default) =>
        db.Tenants.AnyAsync(cancellationToken);

    public Task<Tenant?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Tenants.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);

    public void Add(Tenant tenant) => db.Tenants.Add(tenant);
}

internal sealed class BusinessProfileRepository(LocalDbContext db) : IBusinessProfileRepository
{
    public Task<BusinessProfile?> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        db.BusinessProfiles.FirstOrDefaultAsync(p => p.TenantId == tenantId, cancellationToken);

    public void Add(BusinessProfile profile) => db.BusinessProfiles.Add(profile);
}

internal sealed class BranchRepository(LocalDbContext db) : IBranchRepository
{
    public Task<Branch?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Branches.FirstOrDefaultAsync(b => b.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Branch>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var saved = await db.Branches.Where(b => b.TenantId == tenantId).ToListAsync(cancellationToken);
        return [.. saved, .. db.Branches.Local.Where(b => b.TenantId == tenantId && saved.All(s => s.Id != b.Id))];
    }

    public void Add(Branch branch) => db.Branches.Add(branch);
}

internal sealed class DeviceRepository(LocalDbContext db) : IDeviceRepository
{
    public Task<Device?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Devices.FirstOrDefaultAsync(d => d.Id == id, cancellationToken);

    public Task<bool> AnyInBranchAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        db.Devices.AnyAsync(d => d.BranchId == branchId, cancellationToken);

    public void Add(Device device) => db.Devices.Add(device);
}

internal sealed class AppSettingsRepository(LocalDbContext db, IClock clock) : IAppSettingsRepository
{
    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        (db.AppSettings.Local.FirstOrDefault(s => s.Key == key)
         ?? await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key, cancellationToken))?.Value;

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        var existing = await db.AppSettings.FindAsync([key], cancellationToken);
        if (existing is null)
        {
            db.AppSettings.Add(new AppSetting { Key = key, Value = value, UpdatedAt = clock.UtcNow });
        }
        else
        {
            existing.Value = value;
            existing.UpdatedAt = clock.UtcNow;
        }
    }
}
