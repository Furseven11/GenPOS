using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sales;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 11 Step 2: what the plan's licence allows on the device, online and offline.</summary>
public sealed class PlanLicenceTests : IDisposable
{
    private readonly TestApp _app = new();
    private Guid _branch;
    private Guid _load;

    private FakeStore Store => _app.Store;
    private LicenceGate Gate => _app.Get<LicenceGate>();
    private IAuthorizationService Rights => _app.Get<IAuthorizationService>();
    private ICurrentSession Session => _app.Get<ICurrentSession>();

    public void Dispose() => _app.Dispose();

    private LicencePayload Trial(int days = 30) => new(Guid.Empty, Guid.Empty, "TRIAL", "Free trial", [], 1, 1, false,
        _app.Clock.UtcNow.AddDays(days), 7, _app.Clock.UtcNow);

    private async Task BusinessAsync()
    {
        _branch = (await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand())).BranchId;
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", "135790");
        _load = await _app.Get<ProductManagementHandler>().CreateAsync(new CreateProductCommand("ICE", "Ice", null, ProductType.Service,
            Store.Units.Single(u => u.Code == "PC").Id, Store.TaxCategories.Single(t => t.Code == DefaultTaxCategories.Vat).Id, null, null, false, null, 10m));
    }

    private async Task LinkedOnAsync(LicencePayload? plan)
    {
        await BusinessAsync();
        _app.Cloud.Plan = plan;
        await _app.Get<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand("abcd-efgh-jkmn", "owner-password-1"));
    }

    private Task SellAsync(OrderType order = OrderType.None) => _app.Get<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(
        new CartInput(PriceMode.Auto, [new CartLineInput(_load, Store.Units.Single(u => u.Code == "PC").Id, 1)]) { OrderType = order },
        [new TenderInput("CASH", 10)]));

    private Task<SyncRunResult> SyncAsync() => _app.Get<ISyncService>().SyncNowAsync();

    [Fact]
    public async Task A_business_that_never_linked_or_is_unlimited_has_everything()
    {
        await BusinessAsync();
        (await Gate.NotInPlanAsync()).ShouldBeEmpty();
        await Gate.EnsureFeatureAsync(PlanFeatures.Import);
        (await _app.Get<LicenceStatusHandler>().GetAsync()).ShouldBeNull();

        _app.Cloud.Plan = Trial() with { PlanCode = "UNLIMITED", PlanName = "Unlimited", Features = ["*"], MaxStores = null, MaxDevices = null, EndsAt = null };
        await _app.Get<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand("abcd-efgh-jkmn", "owner-password-1"));
        (await Gate.NotInPlanAsync()).ShouldBeEmpty();
        _app.Clock.Advance(TimeSpan.FromDays(4000));
        await SellAsync();
        (await _app.Get<LicenceStatusHandler>().GetAsync())!.Notice.ShouldBeNull();
    }

    [Fact]
    public async Task The_trial_sells_and_leaves_out_its_features_also_for_the_owner_and_with_approval()
    {
        await LinkedOnAsync(Trial());

        await SellAsync();
        await Rights.EnsureAsync(Permissions.CatalogManage);
        await Rights.EnsureAsync(Permissions.SalesSpecialDiscount);
        await Rights.EnsureAsync(Permissions.ReadingsZ);
        foreach (var permission in new[]
        {
            Permissions.FoodOrders, Permissions.FoodSettingsEdit, Permissions.ServicesSell, Permissions.CustomersCharge, Permissions.PurchasesManage,
            Permissions.SuppliersPay,
        })
        {
            (await Should.ThrowAsync<ForbiddenException>(() => Rights.EnsureAsync(permission))).Message.ShouldContain("not included in the Free trial plan");
            Session.Current!.Has(permission).ShouldBeFalse(permission); // its buttons are gone without a new sign-in
        }

        await Should.ThrowAsync<ValidationException>(() => _app.Get<CatalogCsvHandler>().ImportAsync("sku,name"));
        (await Should.ThrowAsync<ValidationException>(() => _app.Get<BusinessAdministrationHandler>()
            .CreateBranchAsync(new CreateBranchCommand("B2", "Second", null)))).Message.ShouldContain("1 store.");
    }

    [Fact]
    public async Task Food_service_switched_on_before_the_trial_is_off_during_it_and_back_after_an_upgrade()
    {
        await BusinessAsync();
        await _app.Get<FoodHandler>().SaveSettingsAsync(new SaveFoodSettingsCommand(FoodSettings.Default with { Enabled = true }));
        _app.Cloud.Plan = Trial();
        await _app.Get<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand("abcd-efgh-jkmn", "owner-password-1"));

        (await _app.Get<FoodHandler>().GetSettingsAsync()).Enabled.ShouldBeFalse();
        await SellAsync();
        await Should.ThrowAsync<ValidationException>(() => SellAsync(OrderType.DineIn));

        _app.Clock.Advance(TimeSpan.FromMinutes(5));
        _app.Cloud.Plan = _app.Cloud.Plan! with { PlanCode = "PAID", PlanName = "Paid", Features = ["*"], EndsAt = null, IssuedAt = _app.Clock.UtcNow };
        await SyncAsync();
        (await _app.Get<FoodHandler>().GetSettingsAsync()).Enabled.ShouldBeTrue();
        await SellAsync(OrderType.DineIn);
        Session.Current!.Has(Permissions.ServicesSell).ShouldBeTrue();
    }

    [Fact]
    public async Task After_the_grace_days_only_new_sales_stop()
    {
        await LinkedOnAsync(Trial());
        await SellAsync();

        _app.Clock.Advance(TimeSpan.FromDays(24));
        (await _app.Get<LicenceStatusHandler>().GetAsync())!.NoticeTitle.ShouldBe("Free trial ends soon");
        _app.Clock.Advance(TimeSpan.FromDays(7));
        var grace = await _app.Get<LicenceStatusHandler>().GetAsync();
        grace!.Stage.ShouldBe(LicenceStage.Grace);
        grace.Notice!.ShouldContain("You can sell until Jan 18, 2027, 9:00 AM"); // store time
        await SellAsync();

        _app.Clock.Advance(TimeSpan.FromDays(6));
        (await Should.ThrowAsync<ValidationException>(() => SellAsync())).Message.ShouldContain("new sales are off");
        Store.Sales.Count.ShouldBe(2);
        (await _app.Get<SalesQueries>().GetAsync(Store.Sales[0].Id)).ShouldNotBeNull();
        foreach (var permission in new[] { Permissions.ReportsExport, Permissions.EJournalExport, Permissions.BackupExport, Permissions.ReadingsZ, Permissions.CashShift })
        {
            await Rights.EnsureAsync(permission);
        }
    }

    [Fact]
    public async Task Setting_the_clock_back_does_not_bring_the_trial_back_but_the_server_can()
    {
        await LinkedOnAsync(Trial());
        _app.Cloud.FailWith = new CloudRequestException(string.Empty, 0, "offline");
        _app.Clock.Advance(TimeSpan.FromDays(40));
        await SyncAsync();
        _app.Clock.Advance(TimeSpan.FromDays(-39));
        await Should.ThrowAsync<ValidationException>(() => SellAsync());

        _app.Cloud.FailWith = null;
        _app.Cloud.Plan = _app.Cloud.Plan! with { IssuedAt = _app.Clock.UtcNow }; // the clock was wrong, not the trial over
        await SyncAsync();
        await SellAsync();
    }

    [Fact]
    public async Task Suspending_stops_sales_with_the_next_contact()
    {
        await LinkedOnAsync(Trial());
        _app.Clock.Advance(TimeSpan.FromMinutes(5));
        _app.Cloud.Plan = _app.Cloud.Plan! with { Suspended = true, Features = ["*"], IssuedAt = _app.Clock.UtcNow };
        await SyncAsync();
        (await Should.ThrowAsync<ValidationException>(() => SellAsync())).Message.ShouldContain("suspended");
        await Should.ThrowAsync<ForbiddenException>(() => Rights.EnsureAsync(Permissions.ServicesSell));
    }

    [Fact]
    public async Task A_licence_of_another_device_or_with_a_bad_signature_is_not_kept()
    {
        await LinkedOnAsync(Trial());
        var before = Store.Settings[AppSettingKeys.CloudLicence];
        var mine = _app.Cloud.Plan!;
        var (device, tenant) = (mine.DeviceId, mine.TenantId);
        await Should.ThrowAsync<CloudRequestException>(() => Gate.KeepAsync(FakeCloud.Sign(mine with { DeviceId = Guid.CreateVersion7() }), device, tenant));
        await Should.ThrowAsync<CloudRequestException>(() => Gate.KeepAsync(FakeCloud.Sign(mine with { EndsAt = null }, "forged"), device, tenant));
        Store.Settings[AppSettingKeys.CloudLicence].ShouldBe(before);
    }
}
