using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Tests;

public sealed class InventoryTests : IDisposable
{
    private const string OwnerPin = "135790";
    private const string ManagerPin = "246801";
    private const string CashierPin = "975310";

    private readonly TestApp _app = new();
    private Guid _branchId;

    private FakeStore Store => _app.Store;
    private SignInHandler SignIn => _app.Get<SignInHandler>();
    private ProductManagementHandler Products => _app.Get<ProductManagementHandler>();
    private InventoryHandler Inventory => _app.Get<InventoryHandler>();
    private InventoryQueries Queries => _app.Get<InventoryQueries>();

    public void Dispose() => _app.Dispose();

    private Guid Unit(string code) => Store.Units.Single(u => u.Code == code).Id;

    private Guid Tax(string code) => Store.TaxCategories.Single(t => t.Code == code).Id;

    private StockBalance Balance(Guid productId) => Store.Balances.Single(b => b.ProductId == productId && b.BranchId == _branchId);

    private async Task SetUpAsync()
    {
        var business = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        _branchId = business.BranchId;
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        var users = _app.Get<UserManagementHandler>();
        await users.CreateAsync(new CreateUserCommand("mara", "Mara Manager", ManagerPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Manager).Id, business.BranchId)]));
        await users.CreateAsync(new CreateUserCommand("carl", "Carl Cashier", CashierPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
    }

    private Task<Guid> ProductAsync(string sku, string unit = "PC", ProductType type = ProductType.Stock, Guid? categoryId = null) =>
        Products.CreateAsync(new CreateProductCommand(sku, sku + " item", null, type, Unit(unit), Tax("VAT"), categoryId, null, false));

    /// <summary>Rice sold by the kilo, also delivered by the 25 kg sack.</summary>
    private async Task<Guid> RiceAsync()
    {
        var id = await ProductAsync("RICE", "KG");
        await Products.AddPackSizeAsync(new AddPackSizeCommand(id, Unit("SACK"), 25m));
        return id;
    }

    private async Task<string> PostAsync(StockDocumentType type, IReadOnlyList<StockLineInput> lines, AdjustmentReason? reason = null,
        string? supplier = null)
    {
        var id = await Inventory.CreateDraftAsync(new CreateStockDocumentCommand(type));
        await Inventory.SaveDraftAsync(new SaveStockDocumentCommand(id, supplier, null, reason, null, lines));
        return await Inventory.PostAsync(new PostStockDocumentCommand(id));
    }

    private Task<string> DeliverAsync(Guid productId, Guid unitId, decimal qty, decimal cost) =>
        PostAsync(StockDocumentType.Delivery, [new StockLineInput(productId, unitId, qty, cost)], supplier: "NFA Trading");

    [Fact]
    public async Task Add_stock_on_the_product_is_a_delivery_at_the_cost_typed_or_the_present_average()
    {
        await SetUpAsync();
        var rice = await RiceAsync();

        // Nothing to take the cost from yet, so it is asked for and nothing is saved.
        (await Should.ThrowAsync<ValidationException>(() => Inventory.AddStockAsync(new AddStockCommand(rice, Unit("KG"), 5m))))
            .Message.ShouldContain("Type what one costs you");
        Store.Movements.ShouldNotContain(m => m.ProductId == rice);

        await Inventory.AddStockAsync(new AddStockCommand(rice, Unit("SACK"), 1m, 1250m)); // 25 kg at 50.00
        await Inventory.AddStockAsync(new AddStockCommand(rice, Unit("SACK"), 1m));        // 25 kg at the average

        Balance(rice).OnHand.Value.ShouldBe(50m);
        Balance(rice).AverageCost.Amount.ShouldBe(50m);
        Store.Movements.Count(m => m.ProductId == rice && m.Type == StockMovementType.Receipt).ShouldBe(2);
        await Should.ThrowAsync<ValidationException>(() => Inventory.AddStockAsync(new AddStockCommand(rice, Unit("KG"), 0m)));

        await SignIn.SignOutAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await Should.ThrowAsync<Exception>(() => Inventory.AddStockAsync(new AddStockCommand(rice, Unit("KG"), 5m)));
        Balance(rice).OnHand.Value.ShouldBe(50m);
    }

    [Fact]
    public async Task Deliveries_by_the_sack_add_base_units_re_average_the_cost_and_keep_a_cost_lot_each()
    {
        await SetUpAsync();
        var rice = await RiceAsync();

        var first = await DeliverAsync(rice, Unit("SACK"), 2m, 1250m); // 50 kg at 50.00/kg
        await DeliverAsync(rice, Unit("KG"), 50m, 54m);                 // 50 kg at 54.00/kg

        first.ShouldStartWith("DLV-");
        var balance = Balance(rice);
        balance.OnHand.Value.ShouldBe(100m);
        balance.AverageCost.Amount.ShouldBe(52m);
        balance.Value.Amount.ShouldBe(5200m);
        Store.CostLots.Where(l => l.ProductId == rice).Select(l => l.UnitCost.Amount).ShouldBe([50m, 54m]);
        Store.CostLots.First().Supplier.ShouldBe("NFA Trading");
        Store.Movements.Count(m => m.ProductId == rice && m.Type == StockMovementType.Receipt).ShouldBe(2);

        var details = await Queries.GetProductStockAsync(rice);
        details.OnHandText.ShouldBe("4 SACK (100 KG)");
        details.Movements.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Posting_writes_one_outbox_event_and_one_audit_entry()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        var outboxBefore = Store.Outbox.Count;
        var auditBefore = Store.Audit.Count;

        await DeliverAsync(rice, Unit("SACK"), 1m, 1250m);

        Store.Outbox.Count.ShouldBe(outboxBefore + 1);
        Store.Outbox.Last().EventType.ShouldBe(InventoryEvents.DocumentPosted);
        Store.Audit.Skip(auditBefore).Select(a => a.Action).ShouldBe(["stock.delivery_posted"]);
    }

    [Fact]
    public async Task Opening_stock_is_allowed_only_before_any_movement()
    {
        await SetUpAsync();
        var cola = await ProductAsync("COLA");
        var soap = await ProductAsync("SOAP");

        (await Queries.ListOpeningCandidatesAsync()).Select(c => c.ProductId).ShouldBe([cola, soap], ignoreOrder: true);
        var number = await PostAsync(StockDocumentType.Opening, [new StockLineInput(cola, Unit("PC"), 24m, 18m)]);
        number.ShouldStartWith("OPN-");
        Balance(cola).OnHand.Value.ShouldBe(24m);
        Store.Movements.Single(m => m.ProductId == cola).Type.ShouldBe(StockMovementType.Opening);

        (await Queries.ListOpeningCandidatesAsync()).Select(c => c.ProductId).ShouldBe([soap]);
        await Should.ThrowAsync<ValidationException>(() =>
            PostAsync(StockDocumentType.Opening, [new StockLineInput(cola, Unit("PC"), 5m, 18m)]));
        Balance(cola).OnHand.Value.ShouldBe(24m);
    }

    [Fact]
    public async Task Service_items_cannot_have_stock()
    {
        await SetUpAsync();
        var service = await ProductAsync("DELIVERY-FEE", type: ProductType.Service);
        var id = await Inventory.CreateDraftAsync(new CreateStockDocumentCommand(StockDocumentType.Delivery));

        await Should.ThrowAsync<ValidationException>(() => Inventory.SaveDraftAsync(new SaveStockDocumentCommand(id, null, null, null, null,
            [new StockLineInput(service, Unit("PC"), 1m, 10m)])));
    }

    [Fact]
    public async Task Adjustments_need_a_reason_use_the_average_cost_and_never_go_below_zero()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        await DeliverAsync(rice, Unit("SACK"), 1m, 1250m);

        await Should.ThrowAsync<ValidationException>(() =>
            PostAsync(StockDocumentType.Adjustment, [new StockLineInput(rice, Unit("KG"), 2m, Direction: StockLineDirection.Out)]));

        var number = await PostAsync(StockDocumentType.Adjustment,
            [new StockLineInput(rice, Unit("KG"), 3m, 999m, StockLineDirection.Out)], AdjustmentReason.Spoilage);
        number.ShouldStartWith("ADJ-");
        var spoiled = Store.Movements.Single(m => m.Type == StockMovementType.AdjustmentOut);
        spoiled.QuantityDelta.Value.ShouldBe(-3m);
        spoiled.UnitCost.Amount.ShouldBe(50m); // the average, not the cost typed on the line
        spoiled.Reason.ShouldBe(AdjustmentReason.Spoilage);
        Balance(rice).OnHand.Value.ShouldBe(22m);

        await Should.ThrowAsync<ValidationException>(() => PostAsync(StockDocumentType.Adjustment,
            [new StockLineInput(rice, Unit("KG"), 23m, Direction: StockLineDirection.Out)], AdjustmentReason.Damage));
        Store.Movements.Count(m => m.Type == StockMovementType.AdjustmentOut).ShouldBe(1);

        await PostAsync(StockDocumentType.Adjustment, [new StockLineInput(rice, Unit("KG"), 1m)], AdjustmentReason.Found);
        Balance(rice).OnHand.Value.ShouldBe(23m);
        Balance(rice).AverageCost.Amount.ShouldBe(50m);
    }

    [Fact]
    public async Task Opening_a_sack_moves_its_cost_to_the_loose_item()
    {
        await SetUpAsync();
        var sack = await ProductAsync("RICE-SACK", "SACK");
        var loose = await ProductAsync("RICE-LOOSE", "KG");
        await DeliverAsync(sack, Unit("SACK"), 2m, 1250m);

        var number = await Inventory.ConvertAsync(new ConvertStockCommand(sack, Unit("SACK"), 1m, loose, Unit("KG"), 25m, "Opened for retail"));

        number.ShouldStartWith("CNV-");
        Balance(sack).OnHand.Value.ShouldBe(1m);
        Balance(loose).OnHand.Value.ShouldBe(25m);
        Balance(loose).AverageCost.Amount.ShouldBe(50m);
        Store.Movements.Single(m => m.Type == StockMovementType.ConversionIn).UnitCost.Amount.ShouldBe(50m);

        await Should.ThrowAsync<ValidationException>(() =>
            Inventory.ConvertAsync(new ConvertStockCommand(sack, Unit("SACK"), 2m, loose, Unit("KG"), 50m)));
        await Should.ThrowAsync<ValidationException>(() =>
            Inventory.ConvertAsync(new ConvertStockCommand(sack, Unit("SACK"), 1m, sack, Unit("SACK"), 1m)));
    }

    [Fact]
    public async Task A_count_posts_only_the_variance()
    {
        await SetUpAsync();
        var cola = await ProductAsync("COLA");
        var soap = await ProductAsync("SOAP");
        await DeliverAsync(cola, Unit("PC"), 24m, 18m);
        await DeliverAsync(soap, Unit("PC"), 10m, 30m);

        var countId = await Inventory.StartCountAsync(new StartCountCommand(null, Blind: false));
        var draft = await Queries.GetDocumentAsync(countId);
        draft.Lines.Single(l => l.ProductId == cola).Expected.ShouldBe(24m);

        await Should.ThrowAsync<ValidationException>(() => Inventory.PostAsync(new PostStockDocumentCommand(countId)));
        await Inventory.SetCountedAsync(new SetCountedCommand(countId, cola, 22m));
        await Inventory.SetCountedAsync(new SetCountedCommand(countId, soap, 10m));
        var number = await Inventory.PostAsync(new PostStockDocumentCommand(countId));

        number.ShouldStartWith("CNT-");
        var variance = Store.Movements.Single(m => m.Type == StockMovementType.CountVariance);
        variance.ProductId.ShouldBe(cola);
        variance.QuantityDelta.Value.ShouldBe(-2m);
        Balance(cola).OnHand.Value.ShouldBe(22m);
        Balance(soap).OnHand.Value.ShouldBe(10m);
    }

    [Fact]
    public async Task A_count_can_be_limited_to_a_category_and_its_subcategories()
    {
        await SetUpAsync();
        var setup = _app.Get<CatalogSetupHandler>();
        var feeds = await setup.SaveCategoryAsync(new SaveCategoryCommand(null, "Feeds", null));
        var hog = await setup.SaveCategoryAsync(new SaveCategoryCommand(null, "Hog feeds", feeds));
        var starter = await ProductAsync("HOG-STARTER", categoryId: hog);
        await ProductAsync("COLA");

        var countId = await Inventory.StartCountAsync(new StartCountCommand(feeds, Blind: true));

        (await Queries.GetDocumentAsync(countId)).Lines.Select(l => l.ProductId).ShouldBe([starter]);
    }

    [Fact]
    public async Task Cashier_sees_stock_but_not_costs_and_needs_a_manager_to_adjust()
    {
        await SetUpAsync();
        var cola = await ProductAsync("COLA");
        await DeliverAsync(cola, Unit("PC"), 24m, 18m);
        await SignIn.SignOutAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);

        var list = await Queries.ListStockAsync(null);
        list.Rows.Single().OnHand.ShouldBe(24m);
        list.Rows.Single().AverageCost.ShouldBeNull();
        list.TotalValue.ShouldBeNull();
        (await Queries.CanSeeCostsAsync()).ShouldBeFalse();

        await Should.ThrowAsync<ApprovalRequiredException>(() =>
            Inventory.CreateDraftAsync(new CreateStockDocumentCommand(StockDocumentType.Adjustment)));
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.InventoryAdjust, "mara", ManagerPin);
        await Inventory.CreateDraftAsync(new CreateStockDocumentCommand(StockDocumentType.Adjustment, grant.Id));
    }

    [Fact]
    public async Task Reversing_a_delivery_takes_the_stock_back_and_marks_the_lot()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        await DeliverAsync(rice, Unit("SACK"), 1m, 1250m);
        await DeliverAsync(rice, Unit("SACK"), 1m, 1350m);
        var second = Store.StockDocuments.Last(d => d.Type == StockDocumentType.Delivery);

        var number = await Inventory.ReverseAsync(new ReverseStockDocumentCommand(second.Id));

        number.ShouldStartWith("DLV-");
        second.Status.ShouldBe(StockDocumentStatus.Reversed);
        Balance(rice).OnHand.Value.ShouldBe(25m);
        Balance(rice).AverageCost.Amount.ShouldBe(50m);
        Store.CostLots.Single(l => l.DocumentId == second.Id).IsReversed.ShouldBeTrue();
        Store.Movements.Count(m => m.ReversalOfId != null).ShouldBe(1);
        Store.Audit.Last().Action.ShouldBe("stock.document_reversed");

        await Should.ThrowAsync<ValidationException>(() => Inventory.ReverseAsync(new ReverseStockDocumentCommand(second.Id)));
    }

    [Fact]
    public async Task A_delivery_cannot_be_reversed_after_its_stock_was_used()
    {
        await SetUpAsync();
        var cola = await ProductAsync("COLA");
        await DeliverAsync(cola, Unit("PC"), 10m, 18m);
        var delivery = Store.StockDocuments.Single();
        await PostAsync(StockDocumentType.Adjustment, [new StockLineInput(cola, Unit("PC"), 4m, Direction: StockLineDirection.Out)],
            AdjustmentReason.OwnUse);

        await Should.ThrowAsync<ValidationException>(() => Inventory.ReverseAsync(new ReverseStockDocumentCommand(delivery.Id)));
    }

    [Fact]
    public async Task Reorder_level_drives_the_low_and_out_status()
    {
        await SetUpAsync();
        var cola = await ProductAsync("COLA");
        var soap = await ProductAsync("SOAP");
        await DeliverAsync(cola, Unit("PC"), 5m, 18m);
        await Inventory.SetReorderLevelAsync(new SetReorderLevelCommand(cola, 6m));
        await Inventory.SetReorderLevelAsync(new SetReorderLevelCommand(soap, 2m));

        var all = await Queries.ListStockAsync(null);
        all.Rows.Single(r => r.ProductId == cola).Status.ShouldBe(StockStatus.Low);
        all.Rows.Single(r => r.ProductId == soap).Status.ShouldBe(StockStatus.Out);
        all.LowCount.ShouldBe(1);
        all.OutCount.ShouldBe(1);
        (await Queries.ListStockAsync(null, filter: StockFilter.Low)).Rows.Select(r => r.ProductId).ShouldBe([cola]);
        Store.Outbox.Count(o => o.EventType == InventoryEvents.ReorderLevelSet).ShouldBe(2);
    }

    [Fact]
    public async Task Drafts_can_be_deleted_but_posted_documents_cannot()
    {
        await SetUpAsync();
        var cola = await ProductAsync("COLA");
        var draft = await Inventory.CreateDraftAsync(new CreateStockDocumentCommand(StockDocumentType.Delivery));
        await Inventory.DeleteDraftAsync(new DeleteStockDraftCommand(draft));
        Store.StockDocuments.ShouldBeEmpty();

        await DeliverAsync(cola, Unit("PC"), 1m, 18m);
        await Should.ThrowAsync<ValidationException>(() =>
            Inventory.DeleteDraftAsync(new DeleteStockDraftCommand(Store.StockDocuments.Single().Id)));
    }

    [Fact]
    public async Task Screen_save_creates_saves_and_posts_with_one_manager_approval()
    {
        await SetUpAsync();
        var cola = await ProductAsync("COLA");
        await DeliverAsync(cola, Unit("PC"), 10m, 18m);
        await SignIn.SignOutAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);

        var draft = new EditStockDocumentCommand(null, StockDocumentType.Adjustment, null, null, AdjustmentReason.Damage, "Dropped",
            [new StockLineInput(cola, Unit("PC"), 2m, Direction: StockLineDirection.Out)], Post: true);
        await Should.ThrowAsync<ApprovalRequiredException>(() => Inventory.SaveAsync(draft));
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.InventoryAdjust, "mara", ManagerPin);

        var result = await Inventory.SaveAsync(draft with { ApprovalId = grant.Id });

        result.Number.ShouldNotBeNull().ShouldStartWith("ADJ-");
        Balance(cola).OnHand.Value.ShouldBe(8m);
        Store.StockDocuments.Single(d => d.Id == result.DocumentId).ApprovedBy.ShouldNotBeNull();
    }

    [Fact]
    public async Task Screen_save_keeps_a_draft_and_updates_it()
    {
        await SetUpAsync();
        var cola = await ProductAsync("COLA");
        var first = await Inventory.SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "ABC Trading", null, null, null,
            [new StockLineInput(cola, Unit("PC"), 5m, 18m)], Post: false));
        first.Number.ShouldBeNull();

        var second = await Inventory.SaveAsync(new EditStockDocumentCommand(first.DocumentId, StockDocumentType.Delivery, "ABC Trading", "SI-9",
            null, null, [new StockLineInput(cola, Unit("PC"), 6m, 18m)], Post: true));

        second.DocumentId.ShouldBe(first.DocumentId);
        Store.StockDocuments.Count.ShouldBe(1);
        Balance(cola).OnHand.Value.ShouldBe(6m);
    }

    [Fact]
    public async Task Catalog_csv_stock_columns_give_opening_stock_and_reorder_levels_once()
    {
        await SetUpAsync();
        const string csv = """
            sku,name,unit,qty_in_base,type,opening_qty,opening_cost,reorder_level
            RICE,Dinorado rice,KG,,stock,,,50
            RICE,,SACK,25,,4,1250,
            SOAP,Bath soap,PC,,stock,12,18.50,
            FEE,Delivery fee,PC,,service,,,
            """;
        (await _app.Get<CatalogCsvHandler>().ImportAsync(csv)).CanImport.ShouldBeTrue();
        var importer = _app.Get<StockCsvImporter>();

        var preview = await importer.PreviewAsync(csv);
        preview.OpeningLines.ShouldBe(2);
        preview.ReorderLevels.ShouldBe(1);
        var result = await importer.ImportAsync(csv);

        result.Number.ShouldNotBeNull().ShouldStartWith("OPN-");
        var rice = Store.Products.Single(p => p.Sku == "RICE").Id;
        Balance(rice).OnHand.Value.ShouldBe(100m);
        Balance(rice).AverageCost.Amount.ShouldBe(50m);
        Balance(rice).ReorderLevel.Value.ShouldBe(50m);
        Store.Balances.Count(b => b.ProductId == rice).ShouldBe(1);
        Balance(Store.Products.Single(p => p.Sku == "SOAP").Id).OnHand.Value.ShouldBe(12m);

        // The same file again: opening stock is skipped, nothing doubles.
        var again = await importer.ImportAsync(csv);
        again.Skipped.ShouldBe(["RICE", "SOAP"], ignoreOrder: true);
        again.Number.ShouldBeNull();
        Balance(rice).OnHand.Value.ShouldBe(100m);
    }

    [Fact]
    public async Task Catalog_csv_stock_columns_report_errors_and_write_nothing()
    {
        await SetUpAsync();
        await ProductAsync("COLA");
        var service = await ProductAsync("FEE", type: ProductType.Service);
        const string csv = """
            sku,name,unit,opening_qty,opening_cost,reorder_level
            COLA,Cola,PC,10,18,
            FEE,Fee,PC,1,0,
            NOPE,Missing,PC,1,0,
            COLA,Cola,CASE,1,200,
            """;

        var summary = await _app.Get<StockCsvImporter>().ImportAsync(csv);

        summary.Errors.Count.ShouldBe(3);
        summary.CanImport.ShouldBeFalse();
        Store.Movements.ShouldBeEmpty();
        service.ShouldNotBe(Guid.Empty);
    }
}
