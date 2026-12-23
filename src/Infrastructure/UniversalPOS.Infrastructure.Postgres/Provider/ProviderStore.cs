using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Provider;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Infrastructure.Postgres.Provider;

/// <summary>Calls the functions of the provider schema. The login (tm_provider) can't read or change a client's table directly.</summary>
internal sealed class ProviderStore(ProviderDbContext db, IClock clock) : IProviderStore
{
    public async Task<IReadOnlyList<ProviderClient>> ClientsAsync(CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<ProviderClient>($"SELECT l.*, c.last_sign_in, c.owner_name, c.phone FROM provider.client_list() l JOIN provider.client_contacts() c ON c.account_id = l.account_id ORDER BY client_number").ToListAsync(cancellationToken);

    public async Task<ProviderClient?> ClientAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        (await db.Database.SqlQuery<ProviderClient>($"SELECT l.*, c.last_sign_in, c.owner_name, c.phone FROM provider.client_list() l JOIN provider.client_contacts() c ON c.account_id = l.account_id WHERE l.account_id = {accountId}").ToListAsync(cancellationToken)).SingleOrDefault();

    public async Task<IReadOnlyList<ProviderDevice>> DevicesAsync(Guid? accountId = null, CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<ProviderDevice>(
                $"SELECT * FROM provider.device_list() WHERE {accountId}::uuid IS NULL OR account_id = {accountId} ORDER BY client_number, store, name")
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProviderPlan>> PlansAsync(CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<ProviderPlan>($"SELECT * FROM provider.plan_list() ORDER BY is_trial, code").ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProviderModule>> ModulesAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<ProviderModule>($"SELECT * FROM provider.client_modules({accountId})").ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProviderOwner>> OwnersAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<ProviderOwner>($"SELECT * FROM provider.client_owners({accountId}) ORDER BY email").ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProviderInvite>> InvitesAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<ProviderInvite>($"SELECT * FROM provider.client_invites({accountId}) ORDER BY created_at DESC").ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProviderVisit>> VisitsAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<ProviderVisit>($"SELECT * FROM provider.client_visits({accountId}) ORDER BY requested_at DESC LIMIT 50").ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProviderActivity>> ActivityAsync(string? clientNumber, int max, CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<ProviderActivity>($"SELECT id, action, coalesce(detail, '') AS detail, at FROM provider.activity({clientNumber}, {max}) ORDER BY id DESC")
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProviderProblem>> ProblemsAsync(CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<ProviderProblem>($"SELECT * FROM provider.problem_list() ORDER BY at DESC LIMIT 500").ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<StoppedFeature>> StoppedFeaturesAsync(CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<StoppedFeature>($"SELECT * FROM provider.stopped_features()").ToListAsync(cancellationToken);

    public Task<bool> SetFeatureStoppedAsync(string module, bool stopped, CancellationToken cancellationToken = default) =>
        CallAsync<bool>($"SELECT provider.set_feature_stopped({module}, {stopped}) AS \"Value\"", cancellationToken);

    public async Task<ProviderNotes> NotesAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        await db.Clients.AsNoTracking().Where(c => c.AccountId == accountId).Select(c => new ProviderNotes(c.BusinessName, c.OwnerName, c.Phone, c.Note))
            .FirstOrDefaultAsync(cancellationToken) ?? ProviderNotes.Empty;

    public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await work(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public Task<int?> AddClientAsync(Guid accountId, string email, ProviderService service, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        CallAsync<int?>($"SELECT provider.add_client({accountId}, {service.PlanCode}, {email}, {service.EndsAt?.ToUniversalTime()}, {service.MaxStores}, {service.MaxDevices}, {now}) AS \"Value\"", cancellationToken);

    public async Task SaveNotesAsync(Guid accountId, ProviderNotes notes, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notes);
        var row = await db.Clients.FirstOrDefaultAsync(c => c.AccountId == accountId, cancellationToken);
        if (row is null)
        {
            db.Clients.Add(row = new ProviderClientRecord { AccountId = accountId });
        }

        (row.BusinessName, row.OwnerName, row.Phone, row.Note, row.UpdatedAt) =
            (Cut(notes.BusinessName, 200), Cut(notes.OwnerName, 120), Cut(notes.Phone, 40), Cut(notes.Note, 1000), now);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<bool> SetServiceAsync(Guid accountId, ProviderService service, CancellationToken cancellationToken = default) =>
        CallAsync<bool>($"SELECT provider.set_service({accountId}, {service.PlanCode}, {service.EndsAt?.ToUniversalTime()}, {service.MaxStores}, {service.MaxDevices}) AS \"Value\"", cancellationToken);

    public Task<bool> SetSuspendedAsync(Guid accountId, bool suspended, CancellationToken cancellationToken = default) =>
        CallAsync<bool>($"SELECT provider.set_suspended({accountId}, {suspended}) AS \"Value\"", cancellationToken);

    public Task SetModuleAsync(Guid accountId, string module, bool? included, DateTimeOffset? endsAt, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlAsync($"SELECT provider.set_module({accountId}, {module}, {included}, {endsAt?.ToUniversalTime()}, {now})", cancellationToken);

    public Task<bool> BlockDeviceAsync(Guid deviceId, string reason, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        CallAsync<bool>($"SELECT provider.block_device({deviceId}, {reason}, {now}) AS \"Value\"", cancellationToken);

    public Task<bool> InviteNewOwnerAsync(Guid id, Guid accountId, string name, string codeHash, CancellationToken cancellationToken = default) =>
        CallAsync<bool>($"SELECT provider.invite_new_owner({id}, {accountId}, {name}, {codeHash}) AS \"Value\"", cancellationToken);

    public Task<bool> EmailOwnerLinkAsync(Guid id, Guid accountId, Guid? userId, CancellationToken cancellationToken = default) =>
        CallAsync<bool>($"SELECT provider.email_owner_link({id}, {accountId}, {userId}) AS \"Value\"", cancellationToken);

    public Task<string> RequestVisitAsync(Guid id, Guid accountId, string by, string reason, CancellationToken cancellationToken = default) =>
        CallAsync<string>($"SELECT provider.request_visit({id}, {accountId}, {by}, {reason}) AS \"Value\"", cancellationToken);

    public Task<bool> EndVisitAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        CallAsync<bool>($"SELECT provider.end_visit({accountId}) AS \"Value\"", cancellationToken);

    /// <summary>Adds a line to the portal's hash chain; inside <see cref="ExecuteAsync"/> it stands or falls with the change.</summary>
    public async Task AuditAsync(Guid? tenantId, Guid userId, string action, string detail, CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
        {
            await ExecuteAsync(ct => AuditAsync(tenantId, userId, action, detail, ct), cancellationToken);
            return;
        }

        var prev = await CallAsync<string?>($"SELECT portal.lock_audit() AS \"Value\"", cancellationToken) ?? new string('0', 64);
        var now = clock.UtcNow;
        var at = now.AddTicks(-(now.Ticks % 10)); // PostgreSQL keeps microseconds: hash what is stored
        var cut = Cut(detail, 500);
        await db.Database.ExecuteSqlAsync($"""
            SELECT provider.append_audit({tenantId}, {userId}, {action}, {cut}, {at}, {prev}, {PortalAuditLog.HashOf(prev, tenantId, userId, action, cut, at)})
            """, cancellationToken);
    }

    private async Task<T> CallAsync<T>(FormattableString sql, CancellationToken ct) => (await db.Database.SqlQuery<T>(sql).ToListAsync(ct)).Single();

    private static string Cut(string? text, int length) => (text ?? string.Empty).Trim() is { } t && t.Length > length ? t[..length] : (text ?? string.Empty).Trim();
}
