using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

internal sealed class PortalVisits(CloudDbContext db, PortalIdentityDbContext portal, IPortalAuditLog audit) : IPortalVisits
{
    public async Task<IReadOnlyList<PortalVisit>> ListAsync(Guid tenantId, int max, CancellationToken cancellationToken = default) =>
        await db.SupportVisits.AsNoTracking().Where(v => v.TenantId == tenantId).OrderByDescending(v => v.RequestedAt).Take(max)
            .Select(v => new PortalVisit(v.Id, v.Reason, v.RequestedBy, v.RequestedAt, v.RequestEndsAt, v.AnsweredAt, v.Allowed, v.OpenUntil, v.EndedAt, v.EndedBy))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PortalVisitPage>> PagesAsync(Guid tenantId, int max, CancellationToken cancellationToken = default)
    {
        var rows = await portal.Audit.AsNoTracking().Where(a => a.TenantId == tenantId && a.Action == "provider.records_viewed")
            .OrderByDescending(a => a.Id).Take(max).Select(a => new { a.Detail, a.At }).ToListAsync(cancellationToken);
        return rows.ConvertAll(r => new PortalVisitPage(r.Detail?.Split(' ', 2) is [_, var page] ? page : "Reports", r.At)); // after the client number
    }

    public async Task<bool> AnswerAsync(Guid tenantId, Guid userId, Guid visitId, bool allow, CancellationToken cancellationToken = default)
    {
        if (!await CallAsync($"SELECT platform.answer_visit({visitId}, {userId}, {allow}) AS \"Value\"", cancellationToken))
        {
            return false;
        }

        await audit.WriteAsync(tenantId, userId, allow ? "support.allowed" : "support.refused", visitId.ToString(), cancellationToken);
        return true;
    }

    public async Task<bool> EndAsync(Guid tenantId, Guid userId, Guid visitId, CancellationToken cancellationToken = default)
    {
        if (!await CallAsync($"SELECT platform.end_visit({visitId}) AS \"Value\"", cancellationToken))
        {
            return false;
        }

        await audit.WriteAsync(tenantId, userId, "support.ended", visitId.ToString(), cancellationToken);
        return true;
    }

    private async Task<bool> CallAsync(FormattableString sql, CancellationToken ct) => (await db.Database.SqlQuery<bool>(sql).ToListAsync(ct)).Single();
}
