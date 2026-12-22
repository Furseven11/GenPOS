using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Tests;

public sealed class CatalogTests : IDisposable
{
    private const string OwnerPin = "135790";
    private const string ManagerPin = "246801";
    private const string CashierPin = "975310";

    private readonly TestApp _app = new();
    private Guid _branchId;
    private Guid _cashierId;
    private Guid _managerId;

    private FakeStore Store => _app.Store;
    private SignInHandler SignIn => _app.Get<SignInHandler>();
    private ProductManagementHandler Products => _app.Get<ProductManagementHandler>();
    private PriceManagementHandler Prices => _app.Get<PriceManagementHandler>();
    private ProductLookup Lookup => _app.Get<ProductLookup>();
    private CatalogCsvHandler Csv => _app.Get<CatalogCsvHandler>();

    public void Dispose() => _app.Dispose();

    private Guid Unit(string code) => Store.Units.Single(u => u.Code == code).Id;

    private Guid Tax(string code) => Store.TaxCategories.Single(t => t.Code == code).Id;

    /// <summary>Business with owner, manager and cashier; the owner stays signed in.</summary>
    private async Task SetUpAsync()
    {
        var business = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        _branchId = business.BranchId;
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        var users = _app.Get<UserManagementHandler>();
        _managerId = await users.CreateAsync(new CreateUserCommand("mara", "Mara Manager", ManagerPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Manager).Id, business.BranchId)]));
        _cashierId = await users.CreateAsync(new CreateUserCommand("carl", "Carl Cashier", CashierPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
    }

    private Task<Guid> CreateColaAsync(string? barcode = "4800016644306", decimal? price = 25m) =>
        Products.CreateAsync(new CreateProductCommand("COLA-330", "Cola 330ml can", null, ProductType.Stock, Unit("PC"), Tax("VAT"),
            null, null, false, barcode, price));

    [Fact]
    public async Task New_business_gets_units_tax_categories_and_a_default_price_list()
    {
        await SetUpAsync();
        var setup = _app.Get<CatalogSetupHandler>();

        (await setup.ListUnitsAsync()).Select(u => u.Code).ShouldBe(DefaultUnits.All.Select(u => u.Code).Concat(BuiltInCatalog.ExtraUnits.Select(u => u.Code)).Order(StringComparer.Ordinal));
        var tax = await setup.ListTaxCategoriesAsync();
        tax.Single(t => t.Code == "VAT").CurrentRate.ShouldBe(0.12m);
        tax.Single(t => t.Code == "VAT-EXEMPT").CurrentRate.ShouldBe(0m);
        Store.PriceLists.ShouldHaveSingleItem().Code.ShouldBe(PriceList.DefaultCode);
        (await Prices.GetTaxSettingsAsync()).ShouldBe(new TaxSettingsItem(true, true));

        // Seeded ids are derived from the business id, so a second device of the same business seeds identical rows.
        Store.Units.Single(u => u.Code == "PC").Id.ShouldBe(SeedIds.For(Store.Tenants.Single().Id, "unit:PC"));
    }

    [Fact]
    public async Task Owner_creates_a_product_and_the_till_finds_it_by_barcode_with_price_and_vat()
    {
        await SetUpAsync();
        var id = await CreateColaAsync();

        var hit = await Lookup.FindByBarcodeAsync(" 4800016644306 ");
        hit.ShouldNotBeNull();
        hit.ProductId.ShouldBe(id);
        hit.ReceiptName.ShouldBe("Cola 330ml can");
        hit.UnitCode.ShouldBe("PC");
        hit.Price.ShouldBe(25m);
        hit.PriceSource.ShouldBe(PriceSource.DefaultList);
        hit.TaxKind.ShouldBe(TaxKind.Vat);
        hit.TaxRate.ShouldBe(0.12m);
        (await Lookup.FindByBarcodeAsync("4800016644313")).ShouldBeNull();

        Store.Outbox.ShouldContain(o => o.EventType == CatalogEvents.ProductCreated && o.AggregateId == id);
        Store.Outbox.ShouldContain(o => o.EventType == CatalogEvents.PriceSet);
        Store.Audit.ShouldContain(a => a.Action == "product.created" && a.EntityId == id);
        (await Lookup.SearchAsync("cola")).ShouldHaveSingleItem().Price.ShouldBe(25m);
    }

    [Fact]
    public async Task Sku_and_barcode_must_be_unique_across_the_business()
    {
        await SetUpAsync();
        await CreateColaAsync();

        var sameSku = await Should.ThrowAsync<ValidationException>(() => CreateColaAsync(barcode: null));
        sameSku.Message.ShouldContain("COLA-330");

        var other = await Products.CreateAsync(new CreateProductCommand("CHIPS", "Potato chips", null, ProductType.Stock, Unit("PC"),
            Tax("VAT"), null, null, false));
        var taken = await Should.ThrowAsync<ValidationException>(() =>
            Products.AddBarcodeAsync(new AddBarcodeCommand(other, "4800016644306", Unit("PC"))));
        taken.Message.ShouldContain("COLA-330");

        await Should.ThrowAsync<ValidationException>(() =>
            Products.AddBarcodeAsync(new AddBarcodeCommand(other, "4800016644307", Unit("PC")))); // bad check digit
    }

    [Fact]
    public async Task Box_barcode_scans_as_the_box_with_its_own_price()
    {
        await SetUpAsync();
        var id = await CreateColaAsync();
        await Products.AddPackSizeAsync(new AddPackSizeCommand(id, Unit("BOX"), 24m));
        await Products.AddBarcodeAsync(new AddBarcodeCommand(id, "14800016644303", Unit("BOX")));
        await Prices.SetPriceAsync(new SetPriceCommand(id, Unit("BOX"), 560m));

        var hit = await Lookup.FindByBarcodeAsync("14800016644303");
        hit.ShouldNotBeNull();
        hit.UnitCode.ShouldBe("BOX");
        hit.QuantityInBase.ShouldBe(24m);
        hit.Price.ShouldBe(560m);

        // A pack size with barcodes can't be removed until its barcodes are gone.
        await Should.ThrowAsync<ValidationException>(() => Products.RemovePackSizeAsync(new RemovePackSizeCommand(id, Unit("BOX"))));
        await Products.RemoveBarcodeAsync(new RemoveBarcodeCommand(id, "14800016644303"));
        await Products.RemovePackSizeAsync(new RemovePackSizeCommand(id, Unit("BOX")));
        (await Lookup.GetDetailsAsync(id)).Units.ShouldHaveSingleItem().UnitCode.ShouldBe("PC");
    }

    [Fact]
    public async Task Store_price_overrides_the_default_and_scheduled_prices_start_on_time()
    {
        await SetUpAsync();
        var id = await CreateColaAsync();

        await Prices.SetPriceAsync(new SetPriceCommand(id, Unit("PC"), 27m, StoreList: true));
        var store = await Lookup.FindByBarcodeAsync("4800016644306");
        store!.Price.ShouldBe(27m);
        store.PriceSource.ShouldBe(PriceSource.StoreList);
        Store.PriceLists.Count(l => l.BranchId == _branchId).ShouldBe(1);

        var tomorrow = _app.Clock.UtcNow.AddDays(1);
        await Prices.SetPriceAsync(new SetPriceCommand(id, Unit("PC"), null, tomorrow, StoreList: true)); // back to default tomorrow
        await Prices.SetPriceAsync(new SetPriceCommand(id, Unit("PC"), 26m, tomorrow));

        var details = await Lookup.GetDetailsAsync(id);
        var pc = details.Units.Single();
        pc.Price.ShouldBe(27m);
        pc.DefaultPrice.ShouldBe(25m);
        pc.StorePrice.ShouldBe(27m);
        pc.Scheduled.Count.ShouldBe(2);

        _app.Clock.Advance(TimeSpan.FromDays(1));
        var later = await Lookup.FindByBarcodeAsync("4800016644306");
        later!.Price.ShouldBe(26m);
        later.PriceSource.ShouldBe(PriceSource.DefaultList);

        // History is kept: four price rows, none changed.
        Store.Prices.Count.ShouldBe(4);
    }

    [Fact]
    public async Task Prices_cannot_start_in_the_past_or_more_than_a_year_ahead()
    {
        await SetUpAsync();
        var id = await CreateColaAsync();
        var now = _app.Clock.UtcNow;

        await Should.ThrowAsync<ValidationException>(() => Prices.SetPriceAsync(new SetPriceCommand(id, Unit("PC"), 20m, now.AddHours(-1))));
        await Should.ThrowAsync<ValidationException>(() => Prices.SetPriceAsync(new SetPriceCommand(id, Unit("PC"), 20m, now.AddDays(400))));
        await Should.ThrowAsync<ValidationException>(() => Prices.SetPriceAsync(new SetPriceCommand(id, Unit("PC"), null)));
        await Should.ThrowAsync<ValidationException>(() => Prices.SetPriceAsync(new SetPriceCommand(id, Unit("PC"), -1m)));
        await Should.ThrowAsync<ValidationException>(() => Prices.SetPriceAsync(new SetPriceCommand(id, Unit("BOX"), 500m)));
        await Prices.SetPriceAsync(new SetPriceCommand(id, Unit("PC"), 20m, now.AddMinutes(-2))); // small clock drift is fine
    }

    [Fact]
    public async Task Cashier_can_look_up_but_needs_a_manager_to_change_the_catalog()
    {
        await SetUpAsync();
        var id = await CreateColaAsync();
        await SignIn.SignOutAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);

        (await Lookup.FindByBarcodeAsync("4800016644306")).ShouldNotBeNull();
        await Should.ThrowAsync<ApprovalRequiredException>(() => Prices.SetPriceAsync(new SetPriceCommand(id, Unit("PC"), 30m)));
        Store.Prices.Count.ShouldBe(1);

        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.PricesManage, "mara", ManagerPin);
        await Prices.SetPriceAsync(new SetPriceCommand(id, Unit("PC"), 30m, ApprovalId: grant.Id));
        (await Lookup.FindByBarcodeAsync("4800016644306"))!.Price.ShouldBe(30m);
        var audit = Store.Audit.Last(a => a.Action == "price.set");
        audit.UserId.ShouldBe(_cashierId);
        audit.NewValues!.ShouldContain(_managerId.ToString());

        // Single use.
        await Should.ThrowAsync<ForbiddenException>(() => Prices.SetPriceAsync(new SetPriceCommand(id, Unit("PC"), 31m, ApprovalId: grant.Id)));
    }

    [Fact]
    public async Task Manager_role_can_manage_the_catalog_and_prices_by_default()
    {
        await SetUpAsync();
        await SignIn.SignOutAsync();
        await SignIn.SignInWithPinAsync("mara", ManagerPin);

        var id = await CreateColaAsync();
        await Products.UpdateAsync(new UpdateProductCommand(id, "Cola 330 mL", "COLA 330", ProductType.Stock, Tax("VAT"), null, null, true));
        await Products.SetActiveAsync(new SetProductActiveCommand(id, false));

        var details = await Lookup.GetDetailsAsync(id);
        details.Name.ShouldBe("Cola 330 mL");
        details.ReceiptName.ShouldBe("COLA 330");
        details.AllowPriceOverride.ShouldBeTrue();
        details.IsActive.ShouldBeFalse();
        (await Lookup.SearchAsync("cola")).ShouldBeEmpty();
        (await Lookup.SearchAsync("cola", includeInactive: true)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Generated_barcodes_are_valid_in_store_ean13_codes()
    {
        await SetUpAsync();
        var code = await Products.GenerateBarcodeAsync();

        code.Length.ShouldBe(13);
        code.ShouldStartWith("20");
        BarcodeRules.Normalize(code).ShouldBe(code);
    }

    [Fact]
    public async Task Categories_are_at_most_three_levels_and_unique_per_parent()
    {
        await SetUpAsync();
        var setup = _app.Get<CatalogSetupHandler>();
        var bev = await setup.SaveCategoryAsync(new SaveCategoryCommand(null, "Beverages", null));
        var soft = await setup.SaveCategoryAsync(new SaveCategoryCommand(null, "Soft drinks", bev));
        var cola = await setup.SaveCategoryAsync(new SaveCategoryCommand(null, "Cola", soft));

        await Should.ThrowAsync<ValidationException>(() => setup.SaveCategoryAsync(new SaveCategoryCommand(null, "Diet", cola)));
        await Should.ThrowAsync<ValidationException>(() => setup.SaveCategoryAsync(new SaveCategoryCommand(null, "beverages", null)));
        await Should.ThrowAsync<ValidationException>(() => setup.SaveCategoryAsync(new SaveCategoryCommand(bev, "Beverages", cola)));
        (await setup.ListCategoriesAsync()).Select(c => c.Path).ShouldBe(["Beverages", "Beverages › Soft drinks", "Beverages › Soft drinks › Cola"]);
    }

    [Fact]
    public async Task Csv_import_creates_products_categories_brands_pack_sizes_and_prices()
    {
        await SetUpAsync();
        const string csv = """
            sku,name,receipt_name,type,category,brand,unit,qty_in_base,barcodes,price,tax,active
            COLA-330,Cola 330ml can,,stock,Beverages > Soft drinks,FizzCo,PC,1,4800016644306,25.00,VAT,yes
            COLA-330,,,,,,BOX,24,14800016644303,560,,
            RICE-1KG,"Rice, well-milled 1kg",RICE 1KG,stock,Grocery,,KG,1,,58.5,VAT-EXEMPT,
            DELIV,Delivery fee,,service,,,PC,,,50,,
            """;

        var preview = await Csv.PreviewAsync(csv);
        preview.Errors.ShouldBeEmpty();
        preview.NewProducts.ShouldBe(3);
        preview.NewCategories.ShouldBe(3);
        preview.NewBrands.ShouldBe(1);
        preview.PriceChanges.ShouldBe(4);
        Store.Products.ShouldBeEmpty(); // preview writes nothing

        var result = await Csv.ImportAsync(csv);
        result.CanImport.ShouldBeTrue();
        Store.Products.Count.ShouldBe(3);
        var box = await Lookup.FindByBarcodeAsync("14800016644303");
        box!.QuantityInBase.ShouldBe(24m);
        box.Price.ShouldBe(560m);
        (await Lookup.SearchAsync("rice")).ShouldHaveSingleItem().Price.ShouldBe(58.5m);
        Store.Products.Single(p => p.Sku == "DELIV").Type.ShouldBe(ProductType.Service);
        Store.Audit.Count(a => a.Action == "catalog.imported").ShouldBe(1);

        // Importing the export again changes nothing.
        var export = await Csv.ExportAsync();
        var again = await Csv.PreviewAsync(export);
        again.Errors.ShouldBeEmpty();
        again.NewProducts.ShouldBe(0);
        again.UpdatedProducts.ShouldBe(0);
        again.UnchangedProducts.ShouldBe(3);
        again.PriceChanges.ShouldBe(0);
        again.NewCategories.ShouldBe(0);
    }

    [Fact]
    public async Task Csv_import_with_any_bad_row_writes_nothing()
    {
        await SetUpAsync();
        await CreateColaAsync();
        var outboxBefore = Store.Outbox.Count;
        const string csv = """
            sku,name,unit,barcodes,price
            WATER-500,Water 500ml,PC,,15
            CHIPS,Potato chips,XYZ,,30
            JUICE,Juice,PC,4800016644306,40
            BAD SKU!,Bad,PC,,1
            """;

        var result = await Csv.ImportAsync(csv);

        result.CanImport.ShouldBeFalse();
        result.Errors.Select(e => e.Line).ShouldBe([3, 4, 5]);
        result.Errors.Single(e => e.Line == 3).Message.ShouldContain("XYZ");
        result.Errors.Single(e => e.Line == 4).Message.ShouldContain("COLA-330");
        Store.Products.Count.ShouldBe(1);
        Store.Outbox.Count.ShouldBe(outboxBefore);
    }

    [Fact]
    public async Task Csv_export_guards_against_spreadsheet_formulas_and_round_trips()
    {
        await SetUpAsync();
        await Products.CreateAsync(new CreateProductCommand("ODD-1", "=HYPERLINK(\"x\")", "-50% promo", ProductType.Stock, Unit("PC"),
            Tax("VAT"), null, null, false));

        var export = await Csv.ExportAsync();
        export.ShouldContain("\"'=HYPERLINK(\"\"x\"\")\"");
        export.ShouldContain("'-50% promo");

        var again = await Csv.PreviewAsync(export);
        again.Errors.ShouldBeEmpty();
        again.UnchangedProducts.ShouldBe(1);
    }

    [Fact]
    public async Task Cashier_cannot_import_without_approval()
    {
        await SetUpAsync();
        await SignIn.SignOutAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);

        await Should.ThrowAsync<ApprovalRequiredException>(() => Csv.ImportAsync("sku,name,unit\nA,B,PC\n"));
        Store.Products.ShouldBeEmpty();
    }

    [Fact]
    public async Task Startup_keeps_the_device_record_at_the_running_app_version()
    {
        await SetUpAsync();
        var device = Store.Devices.Single();
        var before = device.AppVersion;

        await _app.Get<StartupUpgradeHandler>().RunAsync("0.21.0.22");
        device.AppVersion.ShouldBe("0.21.0.22"); // linking and uploads report this, not the version at setup
        before.ShouldNotBe("0.21.0.22");

        await _app.Get<StartupUpgradeHandler>().RunAsync();
        device.AppVersion.ShouldBe("0.21.0.22"); // no version given: unchanged
    }

    [Fact]
    public async Task Startup_upgrade_grants_new_permissions_to_system_roles_once()
    {
        await SetUpAsync();
        var manager = Store.Roles.Single(r => r.Code == SystemRoles.Manager);
        manager.SetPermissions(manager.PermissionKeys.Except([Permissions.CatalogManage, Permissions.PricesManage]), _app.Clock.UtcNow);
        Store.Settings[StartupUpgradeHandler.PermissionCatalogVersionKey] = "1";

        await _app.Get<StartupUpgradeHandler>().RunAsync();

        manager.PermissionKeys.ShouldContain(Permissions.CatalogManage);
        manager.PermissionKeys.ShouldContain(Permissions.PricesManage);
        Store.Roles.Single(r => r.Code == SystemRoles.Cashier).PermissionKeys.ShouldNotContain(Permissions.CatalogManage);
        Store.Settings[StartupUpgradeHandler.PermissionCatalogVersionKey].ShouldBe(Permissions.CatalogVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var upgrades = Store.Audit.Count(a => a.Action == "role.permissions_upgraded");

        // An owner who later removes the permission keeps it removed: the upgrade runs once.
        manager.SetPermissions(manager.PermissionKeys.Except([Permissions.PricesManage]), _app.Clock.UtcNow);
        await _app.Get<StartupUpgradeHandler>().RunAsync();
        manager.PermissionKeys.ShouldNotContain(Permissions.PricesManage);
        Store.Audit.Count(a => a.Action == "role.permissions_upgraded").ShouldBe(upgrades);
        Store.Units.Count.ShouldBe(DefaultUnits.All.Count + BuiltInCatalog.ExtraUnits.Count); // seeding is idempotent
    }
}
