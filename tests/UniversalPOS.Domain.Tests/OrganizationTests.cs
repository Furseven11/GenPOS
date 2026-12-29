using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Domain.Tests;

public class OrganizationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static Tenant NewTenant(string code = "ACME") => new(Guid.CreateVersion7(), code, "Acme Trading", Now);

    private static Branch NewBranch(Tenant tenant, string code = "MAIN") =>
        new(Guid.CreateVersion7(), tenant.Id, code, "Main Store", null, Now);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("HAS SPACE")]
    [InlineData("-LEADING")]
    [InlineData("TOO-LONG-CODE-1234567")]
    [InlineData("émoji")]
    public void Tenant_code_is_required_and_well_formed(string? code)
    {
        Should.Throw<DomainException>(() => new Tenant(Guid.CreateVersion7(), code!, "Name", Now));
    }

    [Fact]
    public void Codes_are_normalised_to_upper_case()
    {
        NewTenant("acme-01").Code.ShouldBe("ACME-01");
    }

    [Fact]
    public void Branch_code_is_required()
    {
        var tenant = NewTenant();
        Should.Throw<DomainException>(() => new Branch(Guid.CreateVersion7(), tenant.Id, "", "Main", null, Now));
    }

    [Fact]
    public void Ids_must_be_uuid_v7()
    {
        Should.Throw<DomainException>(() => new Tenant(Guid.Empty, "ACME", "Acme", Now));
        Should.Throw<DomainException>(() => new Tenant(Guid.NewGuid(), "ACME", "Acme", Now));
    }

    [Fact]
    public void Timestamps_must_be_utc()
    {
        var manila = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.FromHours(8));
        Should.Throw<DomainException>(() => new Tenant(Guid.CreateVersion7(), "ACME", "Acme", manila));
    }

    [Fact]
    public void Branch_requires_a_tenant()
    {
        Should.Throw<DomainException>(() => new Branch(Guid.CreateVersion7(), Guid.Empty, "MAIN", "Main", null, Now));
    }

    [Fact]
    public void Device_takes_tenant_from_its_branch()
    {
        var tenant = NewTenant();
        var branch = NewBranch(tenant);
        var device = new Device(Guid.CreateVersion7(), branch, "Counter 1", DevicePlatform.Android, "0.1.0", Now);

        device.TenantId.ShouldBe(tenant.Id);
        device.BranchId.ShouldBe(branch.Id);
    }

    [Fact]
    public void Device_cannot_move_to_another_tenants_branch()
    {
        var tenantA = NewTenant("A");
        var tenantB = NewTenant("B");
        var device = new Device(Guid.CreateVersion7(), NewBranch(tenantA), "Counter 1", DevicePlatform.Android, "0.1.0", Now);

        Should.Throw<DomainException>(() => device.MoveToBranch(NewBranch(tenantB), Now));
        device.TenantId.ShouldBe(tenantA.Id);
    }

    [Fact]
    public void Device_can_move_within_same_tenant_and_version_increments()
    {
        var tenant = NewTenant();
        var device = new Device(Guid.CreateVersion7(), NewBranch(tenant), "Counter 1", DevicePlatform.Windows, "0.1.0", Now);
        var second = NewBranch(tenant, "B2");

        device.MoveToBranch(second, Now.AddMinutes(1));

        device.BranchId.ShouldBe(second.Id);
        device.RowVersion.ShouldBe(2);
    }

    [Fact]
    public void Device_cannot_be_registered_to_inactive_branch()
    {
        var branch = NewBranch(NewTenant());
        branch.Deactivate(Now);
        Should.Throw<DomainException>(() => new Device(Guid.CreateVersion7(), branch, "C1", DevicePlatform.Android, "0.1.0", Now));
    }

    [Fact]
    public void Business_profile_defaults_and_currency_validation()
    {
        var tenant = NewTenant();
        var profile = new BusinessProfile(Guid.CreateVersion7(), tenant.Id, "Acme Trading Inc.", null, null, Now);
        profile.CurrencyCode.ShouldBe("PHP");
        profile.TimeZone.ShouldBe("Asia/Manila");
        profile.DisplayName.ShouldBe("Acme Trading Inc.");

        Should.Throw<DomainException>(() =>
            new BusinessProfile(Guid.CreateVersion7(), tenant.Id, "Acme", null, null, Now, currencyCode: "PESO"));
    }
}

public class ValidationMessageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Messages_name_the_field_the_user_sees()
    {
        Should.Throw<DomainException>(() => new Tenant(Guid.CreateVersion7(), "Azzy Store", "Azzy", Now))
            .Message.ShouldStartWith("Business code may contain only letters, digits and hyphens (no spaces)");
        Should.Throw<DomainException>(() => new Branch(Guid.CreateVersion7(), Guid.CreateVersion7(), "Main Store", "Main", null, Now))
            .Message.ShouldStartWith("Branch code");
        Should.Throw<DomainException>(() => new Branch(Guid.CreateVersion7(), Guid.CreateVersion7(), "MAIN", " ", null, Now))
            .Message.ShouldBe("Branch name is required.");
    }
}
