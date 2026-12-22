using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>Used only by <c>dotnet ef</c> for the portal user migrations.</summary>
internal sealed class DesignTimePortalIdentityDbContextFactory : IDesignTimeDbContextFactory<PortalIdentityDbContext>
{
    public PortalIdentityDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("ConnectionStrings__Cloud") ?? "Host=localhost;Database=universalpos_dev";
        return new PortalIdentityDbContext(new DbContextOptionsBuilder<PortalIdentityDbContext>()
            .UseNpgsql(cs, npg => npg.MigrationsHistoryTable("__ef_migrations_history", PortalIdentityDbContext.Schema))
            .UseSnakeCaseNamingConvention()
            .Options);
    }
}
