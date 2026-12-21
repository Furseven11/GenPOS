using Microsoft.EntityFrameworkCore;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Infrastructure.Postgres.Persistence;

/// <summary>Cloud database (PostgreSQL). Devices never connect to it directly; only the Cloud API does.</summary>
public sealed class CloudDbContext(DbContextOptions<CloudDbContext> options) : DbContext(options)
{
    public const string PlatformSchema = "platform";
    public const string OrganizationSchema = "organization";
    public const string IdentitySchema = "identity";
    public const string SyncSchema = "sync";
    public const string ReportingSchema = "reporting";

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<BusinessProfile> BusinessProfiles => Set<BusinessProfile>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<CloudInboxRecord> SyncInbox => Set<CloudInboxRecord>();
    public DbSet<ActivationCode> ActivationCodes => Set<ActivationCode>();
    public DbSet<DeviceCredential> DeviceCredentials => Set<DeviceCredential>();
    public DbSet<DeviceRefreshToken> DeviceRefreshTokens => Set<DeviceRefreshToken>();
    public DbSet<DeviceNonce> DeviceNonces => Set<DeviceNonce>();
    public DbSet<CloudSaleRecord> Sales => Set<CloudSaleRecord>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(19, 4);
        configurationBuilder.Properties<Money>().HaveConversion<MoneyToDecimalConverter>().HavePrecision(19, 4);
        configurationBuilder.Properties<Quantity>().HaveConversion<QuantityToDecimalConverter>().HavePrecision(19, 4);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CloudDbContext).Assembly);
    }
}

internal sealed class MoneyToDecimalConverter()
    : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<Money, decimal>(m => m.Amount, v => new Money(v));

internal sealed class QuantityToDecimalConverter()
    : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<Quantity, decimal>(q => q.Value, v => new Quantity(v));
