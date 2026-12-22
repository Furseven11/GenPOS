using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Customers;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Sprint 10 Step 3: the device's download against the real SQLite catalog, with a fake cloud.</summary>
public sealed class SyncPullPersistenceTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly PullCloud _cloud = new();
    private LocalDatabase _db = null!;
    private Guid _tenant;

    public async Task InitializeAsync()
    {
        _db = await LocalDatabase.CreateAsync(configure: s => s.Replace(ServiceDescriptor.Transient<ICloudSyncApi>(_ => _cloud)));
        var business = await _db.CreateBusinessAsync();
        _tenant = business.TenantId;
        await _db.Services.GetRequiredService<IDeviceKeyStore>().CreateKeyAsync();
        await _db.Services.GetRequiredService<IDeviceCredentialVault>()
            .SaveAsync(new StoredDeviceCredential(business.DeviceId, "refresh", DateTimeOffset.UtcNow.AddDays(30)));
    }

    public async Task DisposeAsync() => await _db.DisposeAsync();

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _db.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin);
        return await action(scope.ServiceProvider);
    }

    private Task<Guid> Unit(string code) => _db.WithDbAsync(d => d.Units.Where(u => u.Code == code).Select(u => u.Id).SingleAsync());

    private Task<Guid> Vat() => _db.WithDbAsync(d => d.TaxCategories.Where(t => t.Code == "VAT").Select(t => t.Id).SingleAsync());

    private void Serve(string kind, Guid id, long version, object payload) =>
        _cloud.Master.Add(new SyncChangeDto(_cloud.Master.Count + 1, kind, id, version, JsonSerializer.SerializeToElement(payload, Web)));

    private object ProductPayload(Guid id, string sku, string name, Guid unit, Guid vat, string[] barcodes, Guid? category = null) => new
    {
        id, tenantId = _tenant, sku, name, type = "NonStock", baseUnitId = unit, taxCategoryId = vat, categoryId = category, isActive = true,
        returnable = true, units = new[] { new { unitId = unit, quantityInBase = 1m } }, barcodes = barcodes.Select(b => new { code = b, unitId = unit }),
        updatedAt = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task Download_takes_newer_server_copies_keeps_newer_local_ones_and_holds_back_what_clashes()
    {
        var pc = await Unit("PC");
        var vat = await Vat();
        var mine = await InScopeAsync(sp => sp.GetRequiredService<ProductManagementHandler>().CreateAsync(
            new CreateProductCommand("100001", "Coke 1L", null, ProductType.NonStock, pc, vat, null, null, false, "4800000000019", 65m)));
        var sync = _db.Services.GetRequiredService<ISyncService>();
        (await sync.SyncNowAsync()).Error.ShouldBeNull(); // uploads the history first
        var outboxBefore = await _db.WithDbAsync(d => d.SyncOutbox.CountAsync());

        // The portal renamed my product (version 5), another device made a product in a new category with a price,
        // a stale copy of my product (version 1) comes late, and a product clashes with my SKU.
        var categoryId = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var clash = Guid.CreateVersion7();
        var defaultList = SeedIds.For(_tenant, "price-list:default");
        Serve("product", mine, 5, ProductPayload(mine, "100001", "Coca-Cola 1L", pc, vat, ["4800000000019", "4800000000026"]));
        Serve("category", categoryId, 1, new { id = categoryId, tenantId = _tenant, name = "Drinks", isActive = true });
        Serve("product", other, 2, ProductPayload(other, "100002", "Sprite 1L", pc, vat, ["4800000000033"], categoryId));
        Serve("price", Guid.CreateVersion7(), 1, new { tenantId = _tenant, priceListId = defaultList, productId = other, unitId = pc, amount = 60m,
            usesDefault = false, effectiveFrom = DateTimeOffset.UtcNow.AddMinutes(-1), createdAt = DateTimeOffset.UtcNow });
        Serve("product", mine, 1, ProductPayload(mine, "100001", "OLD NAME", pc, vat, []));
        Serve("product", clash, 1, ProductPayload(clash, "100001", "Someone else's 100001", pc, vat, []));

        var run = await sync.SyncNowAsync();
        run.Error.ShouldBeNull();
        run.Pulled.ShouldBe(6);

        var products = await _db.WithDbAsync(d => d.Products.AsNoTracking().Include(p => p.Barcodes).ToListAsync());
        var renamed = products.Single(p => p.Id == mine);
        renamed.Name.ShouldBe("Coca-Cola 1L");
        renamed.RowVersion.ShouldBe(5);
        renamed.Barcodes.Select(b => b.Code).OrderBy(c => c).ShouldBe(["4800000000019", "4800000000026"]);
        var sprite = products.Single(p => p.Id == other);
        sprite.CategoryId.ShouldBe(categoryId);
        products.ShouldNotContain(p => p.Id == clash);
        (await _db.WithDbAsync(d => d.ProductPrices.CountAsync(p => p.ProductId == other))).ShouldBe(1);

        // Nothing downloaded is uploaded again, and the clash waits with its reason.
        (await _db.WithDbAsync(d => d.SyncOutbox.CountAsync())).ShouldBe(outboxBefore);
        var stored = await _db.WithDbAsync(d => d.AppSettings.Where(s => s.Key == AppSettingKeys.SyncPullProblems).Select(s => s.Value).SingleAsync());
        stored.ShouldContain("already used by Coca-Cola 1L");

        // The clash is fixed on the portal (new SKU, version 2): the next download applies it and clears the problem.
        Serve("product", clash, 2, ProductPayload(clash, "100003", "Someone else's item", pc, vat, []));
        (await sync.SyncNowAsync()).Pulled.ShouldBe(1);
        (await _db.WithDbAsync(d => d.Products.AsNoTracking().SingleAsync(p => p.Id == clash))).Sku.ShouldBe("100003");
        (await _db.WithDbAsync(d => d.AppSettings.Where(s => s.Key == AppSettingKeys.SyncPullProblems).Select(s => s.Value).SingleAsync()))
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task A_product_waiting_for_its_unit_is_applied_once_the_unit_arrives()
    {
        var vat = await Vat();
        var tub = Guid.CreateVersion7();
        var product = Guid.CreateVersion7();
        var sync = _db.Services.GetRequiredService<ISyncService>();
        Serve("product", product, 1, ProductPayload(product, "200001", "Ice cream tub", tub, vat, []));
        (await sync.SyncNowAsync()).Error.ShouldBeNull();
        (await _db.WithDbAsync(d => d.Products.AnyAsync(p => p.Id == product))).ShouldBeFalse();

        Serve("unit", tub, 1, new { id = tub, tenantId = _tenant, code = "TUB", name = "Tub", decimalPlaces = 0, isActive = true });
        (await sync.SyncNowAsync()).Error.ShouldBeNull();
        (await _db.WithDbAsync(d => d.Products.AnyAsync(p => p.Id == product))).ShouldBeTrue();
    }

    [Fact]
    public async Task Customers_and_suppliers_from_other_devices_arrive_and_a_code_clash_waits()
    {
        var mine = await InScopeAsync(sp => sp.GetRequiredService<CustomerHandler>().AddAsync(new AddCustomerCommand("C0001", "Aling Nena", null, null, null, 500m)));
        var sync = _db.Services.GetRequiredService<ISyncService>();
        (await sync.SyncNowAsync()).Error.ShouldBeNull();

        var other = Guid.CreateVersion7();
        var clash = Guid.CreateVersion7();
        var supplier = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        Serve("customer", mine, 4, new { id = mine, tenantId = _tenant, code = "C0001", name = "Aling Nena Cruz", creditLimit = 1000m, termsDays = 15,
            status = "Blocked", updatedAt = now });
        Serve("customer", other, 1, new { id = other, tenantId = _tenant, code = "C0002", name = "Mang Tonyo", creditLimit = 0m, status = "Active", updatedAt = now });
        Serve("customer", clash, 1, new { id = clash, tenantId = _tenant, code = "C0001", name = "Other store's C0001", creditLimit = 0m, status = "Active",
            updatedAt = now });
        Serve("supplier", supplier, 2, new { id = supplier, tenantId = _tenant, code = "S0001", name = "Feeds Trading", contactPerson = "Ate Joy",
            tinProtected = "not-readable-here", termsDays = 30, status = "Active", updatedAt = now });

        (await sync.SyncNowAsync()).Error.ShouldBeNull();
        var customers = await _db.WithDbAsync(d => d.Customers.AsNoTracking().ToListAsync());
        var nena = customers.Single(c => c.Id == mine);
        nena.Name.ShouldBe("Aling Nena Cruz");
        nena.CreditLimit.Amount.ShouldBe(1000m);
        nena.TermsDays.ShouldBe(15);
        nena.Status.ShouldBe(CustomerStatus.Blocked);
        customers.ShouldContain(c => c.Id == other && c.Name == "Mang Tonyo");
        customers.ShouldNotContain(c => c.Id == clash);
        var feeds = await _db.WithDbAsync(d => d.Suppliers.AsNoTracking().SingleAsync(x => x.Id == supplier));
        feeds.ContactPerson.ShouldBe("Ate Joy");
        feeds.TermsDays.ShouldBe(30);
        feeds.TinProtected.ShouldBeNull(); // another device's encrypted TIN is not copied
        (await _db.WithDbAsync(d => d.AppSettings.Where(s => s.Key == AppSettingKeys.SyncPullProblems).Select(s => s.Value).SingleAsync()))
            .ShouldContain("Customer code C0001 is already used here by Aling Nena Cruz");
    }

    [Fact]
    public async Task A_portal_PIN_reset_clears_the_PIN_once_and_the_only_owner_is_never_taken_away()
    {
        var cashierRole = await _db.WithDbAsync(d => d.Roles.Where(r => r.Code == "CASHIER").Select(r => r.Id).SingleAsync());
        var branch = await _db.WithDbAsync(d => d.Branches.Select(b => b.Id).FirstAsync());
        var maria = await InScopeAsync(sp => sp.GetRequiredService<UserManagementHandler>().CreateAsync(new CreateUserCommand("maria", "Maria", "112233", null,
            [branch], [new RoleAssignmentInput(cashierRole, null)])));
        var sync = _db.Services.GetRequiredService<ISyncService>();
        (await sync.SyncNowAsync()).Error.ShouldBeNull();
        var version = await _db.WithDbAsync(d => d.Users.Where(u => u.Id == maria).Select(u => u.RowVersion).SingleAsync());

        var reset = Guid.CreateVersion7();
        object Maria(long v) => new
        {
            id = maria, tenantId = _tenant, username = "maria", displayName = "Maria Santos", status = "Active", branches = new[] { branch },
            roles = new[] { new { roleId = cashierRole, branchId = (Guid?)null } }, pinResetId = reset, rowVersion = v, updatedAt = DateTimeOffset.UtcNow,
        };
        Serve("user", maria, version + 1, Maria(version + 1));
        (await sync.SyncNowAsync()).Error.ShouldBeNull();
        var after = await _db.WithDbAsync(d => d.Users.AsNoTracking().SingleAsync(u => u.Id == maria));
        after.PinHash.ShouldBeNull();
        after.DisplayName.ShouldBe("Maria Santos");

        // A manager sets a new PIN on the device; the same reset coming again leaves it alone.
        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<UserManagementHandler>().ResetPinAsync(new ResetUserPinCommand(maria, "445566"));
            return 0;
        });
        Serve("user", maria, version + 2, Maria(version + 2));
        (await sync.SyncNowAsync()).Error.ShouldBeNull();
        (await _db.WithDbAsync(d => d.Users.AsNoTracking().SingleAsync(u => u.Id == maria))).PinHash.ShouldNotBeNull();

        // A password reset from the portal removes Maria's password once; her new PIN stays.
        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<UserManagementHandler>().SetPasswordAsync(new SetUserPasswordCommand(maria, "maria password 1"));
            return 0;
        });
        var passwordReset = Guid.CreateVersion7();
        Serve("user", maria, version + 3, new
        {
            id = maria, tenantId = _tenant, username = "maria", displayName = "Maria Santos", status = "Active", branches = new[] { branch },
            roles = new[] { new { roleId = cashierRole, branchId = (Guid?)null } }, pinResetId = reset, passwordResetId = passwordReset,
            rowVersion = version + 3, updatedAt = DateTimeOffset.UtcNow,
        });
        (await sync.SyncNowAsync()).Error.ShouldBeNull();
        var reset2 = await _db.WithDbAsync(d => d.Users.AsNoTracking().SingleAsync(u => u.Id == maria));
        reset2.PasswordHash.ShouldBeNull();
        reset2.PinHash.ShouldNotBeNull();

        // Disabling the only owner from elsewhere waits instead of locking everybody out.
        var owner = await _db.WithDbAsync(d => d.Users.AsNoTracking().SingleAsync(u => u.Username == LocalDatabase.OwnerUsername));
        Serve("user", owner.Id, owner.RowVersion + 5, new
        {
            id = owner.Id, tenantId = _tenant, username = owner.Username, displayName = owner.DisplayName, status = "Disabled", branches = new[] { branch },
            roles = owner.RoleAssignments.Select(a => new { roleId = a.RoleId, branchId = a.BranchId }), updatedAt = DateTimeOffset.UtcNow,
        });
        (await sync.SyncNowAsync()).Error.ShouldBeNull();
        (await _db.WithDbAsync(d => d.Users.AsNoTracking().SingleAsync(u => u.Id == owner.Id))).IsActive.ShouldBeTrue();
        (await _db.WithDbAsync(d => d.AppSettings.Where(s => s.Key == AppSettingKeys.SyncPullProblems).Select(s => s.Value).SingleAsync()))
            .ShouldContain("only owner on this device");
    }

    private sealed class PullCloud : ICloudSyncApi
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        public List<SyncChangeDto> Master { get; } = [];

        public Task<PushBatchResponse> PushAsync(byte[] body, string signatureBase64, CancellationToken cancellationToken = default)
        {
            var request = JsonSerializer.Deserialize<PushBatchRequest>(body, Json)!;
            return Task.FromResult(new PushBatchResponse(request.BatchId, DateTimeOffset.UtcNow,
                request.Events.Select(e => new SyncEventAck(e.EventId, SyncAckStatus.Accepted, null)).ToList()));
        }

        public Task<PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default)
        {
            var page = Master.Where(m => m.Sequence > after).OrderBy(m => m.Sequence).Take(max + 1).ToList();
            var take = page.Take(max).ToList();
            return Task.FromResult(new PullResponse("master", take.Count == 0 ? after : take[^1].Sequence, page.Count > max, take));
        }
    }
}
