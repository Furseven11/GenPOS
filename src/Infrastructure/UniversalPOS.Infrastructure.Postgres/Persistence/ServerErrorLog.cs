using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;

namespace UniversalPOS.Infrastructure.Postgres.Persistence;

internal sealed class ServerErrorLog(CloudDbContext db) : IServerErrorLog
{
    public Task WriteAsync(string source, Guid? tenantId, string place, string kind, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlAsync($"SELECT platform.log_error({source}, {tenantId}, {place}, {kind})", cancellationToken);
}
