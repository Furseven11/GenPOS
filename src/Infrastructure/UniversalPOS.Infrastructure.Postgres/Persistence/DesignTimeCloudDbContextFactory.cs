using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace UniversalPOS.Infrastructure.Postgres.Persistence;

/// <summary>
/// Used only by <c>dotnet ef</c>. Generating migrations does not connect; applying them reads
/// <c>ConnectionStrings__Cloud</c> from the environment (never from the repo).
/// </summary>
internal sealed class DesignTimeCloudDbContextFactory : IDesignTimeDbContextFactory<CloudDbContext>
{
    public CloudDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("ConnectionStrings__Cloud") ?? "Host=localhost;Database=universalpos_dev";
        return new CloudDbContext(new DbContextOptionsBuilder<CloudDbContext>()
            .UseNpgsql(cs, npg => npg.MigrationsHistoryTable("__ef_migrations_history", CloudDbContext.PlatformSchema))
            .UseSnakeCaseNamingConvention()
            .Options);
    }
}
