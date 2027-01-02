using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Devices;

internal sealed class CloudDeviceStore(CloudDbContext db) : ICloudDeviceStore
{
    public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (db.Database.CurrentTransaction is not null)
        {
            await work(cancellationToken);
            return;
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await work(cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task<Guid?> TenantOfDeviceAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        (await db.Database.SqlQuery<Guid?>($"SELECT identity.tenant_of_device({deviceId}) AS \"Value\"").ToListAsync(cancellationToken)).Single();

    public async Task<BusinessClash> FindBusinessClashAsync(Guid tenantId, string code, CancellationToken cancellationToken = default) =>
        (await db.Database.SqlQuery<string?>($"SELECT platform.business_clash({tenantId}, {code}) AS \"Value\"").ToListAsync(cancellationToken)).Single() switch
        {
            null => BusinessClash.None,
            "id" => BusinessClash.SameBusiness,
            _ => BusinessClash.CodeInUse,
        };

    public Task<ActivationCode?> FindActivationCodeAsync(string codeHash, CancellationToken cancellationToken = default) =>
        db.ActivationCodes.FirstOrDefaultAsync(c => c.CodeHash == codeHash, cancellationToken);

    public void Add(ActivationCode code) => db.ActivationCodes.Add(code);

    public Task<Tenant?> GetTenantAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Tenants.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);

    public Task<Tenant?> GetTenantByCodeAsync(string code, CancellationToken cancellationToken = default) =>
        db.Tenants.FirstOrDefaultAsync(t => t.Code == code, cancellationToken);

    public Task<BusinessProfile?> GetProfileAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        db.BusinessProfiles.FirstOrDefaultAsync(p => p.TenantId == tenantId, cancellationToken);

    public Task<Branch?> GetBranchAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Branches.FirstOrDefaultAsync(b => b.Id == id, cancellationToken);

    public Task<Branch?> GetBranchByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken = default) =>
        db.Branches.FirstOrDefaultAsync(b => b.TenantId == tenantId && b.Code == code, cancellationToken);

    public Task<Device?> GetDeviceAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Devices.FirstOrDefaultAsync(d => d.Id == id, cancellationToken);

    public void Add(Tenant tenant) => db.Tenants.Add(tenant);

    public void Add(BusinessProfile profile) => db.BusinessProfiles.Add(profile);

    public void Add(Branch branch) => db.Branches.Add(branch);

    public void Add(Device device) => db.Devices.Add(device);

    public Task<DeviceCredential?> GetCredentialAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        db.DeviceCredentials.FirstOrDefaultAsync(c => c.DeviceId == deviceId, cancellationToken);

    public void Add(DeviceCredential credential) => db.DeviceCredentials.Add(credential);

    public Task<DeviceRefreshToken?> FindRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        db.DeviceRefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

    public void Add(DeviceRefreshToken token) => db.DeviceRefreshTokens.Add(token);

    public async Task RevokeRefreshTokensAsync(Guid deviceId, Guid? familyId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var tokens = await db.DeviceRefreshTokens
            .Where(t => t.DeviceId == deviceId && t.RevokedAt == null && (familyId == null || t.FamilyId == familyId))
            .ToListAsync(cancellationToken);
        foreach (var t in tokens)
        {
            t.Revoke(now);
        }
    }

    public Task<bool> WasFamilyUsedAfterAsync(DeviceRefreshToken token, CancellationToken cancellationToken = default) =>
        db.DeviceRefreshTokens.AnyAsync(t => t.FamilyId == token.FamilyId && t.Id != token.Id && t.UsedAt != null && t.UsedAt >= token.UsedAt,
            cancellationToken);

    public async Task RevokeUnusedTokensAsync(Guid familyId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        foreach (var t in await db.DeviceRefreshTokens.Where(t => t.FamilyId == familyId && t.UsedAt == null && t.RevokedAt == null)
                     .ToListAsync(cancellationToken))
        {
            t.Revoke(now);
        }
    }

    public Task<bool> HasLiveRefreshTokenAsync(Guid deviceId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        db.DeviceRefreshTokens.AnyAsync(t => t.DeviceId == deviceId && t.UsedAt == null && t.RevokedAt == null && t.ExpiresAt > now, cancellationToken);

    public async Task<bool> IsContinuedByAnotherCounterAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        (await db.Database.SqlQuery<bool>(
            $"SELECT EXISTS (SELECT 1 FROM sync.counter_continuations WHERE from_device_id = {deviceId}) AS \"Value\"")
            .ToListAsync(cancellationToken)).Single();

    public Task<DeviceNonce?> FindNonceAsync(Guid deviceId, string nonceHash, CancellationToken cancellationToken = default) =>
        db.DeviceNonces.FirstOrDefaultAsync(n => n.DeviceId == deviceId && n.NonceHash == nonceHash, cancellationToken);

    public void Add(DeviceNonce nonce) => db.DeviceNonces.Add(nonce);

    public Task PruneNoncesAsync(Guid deviceId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        db.DeviceNonces.Where(n => n.DeviceId == deviceId && (n.UsedAt != null || n.ExpiresAt <= now))
            .ExecuteDeleteAsync(cancellationToken);

    public async Task<IReadOnlyList<DeviceListItem>> ListDevicesAsync(CancellationToken cancellationToken = default) =>
        await (from d in db.Devices.AsNoTracking()
               join t in db.Tenants.AsNoTracking() on d.TenantId equals t.Id
               join b in db.Branches.AsNoTracking() on d.BranchId equals b.Id
               join c in db.DeviceCredentials.AsNoTracking() on d.Id equals c.DeviceId into creds
               from c in creds.DefaultIfEmpty()
               orderby t.Code, b.Code, d.DeviceName
               select new DeviceListItem(d.Id, d.DeviceName, t.Code, b.Code, d.Platform.ToString(),
                   c == null ? null : c.Status.ToString(), c == null ? null : c.EnrolledAt, c == null ? null : c.RevokedAt))
            .ToListAsync(cancellationToken);
}
