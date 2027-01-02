using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.EServices;
using UniversalPOS.Application.Expenses;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Sync;

/// <summary>
/// Server side (Sprint 10 Step 1): turns inbox events into cloud tables. Checks every event belongs to the tenant and
/// branch of the device that sent it; anything wrong or unreadable is parked with its reason and never blocks the rest.
/// Step 1 writes the sales table; Step 2 part B adds payments, returns, stock movements, reorder levels, products, units,
/// categories, customers and their ledger, suppliers and their ledger, e-wallet services, expenses and Z-readings.
/// Sprint 13 files stock transfers between stores for the two stores' download.
/// Step 3 files master data (catalog, customers, suppliers, stores, roles, users) for the devices' download.
/// Other record types (open orders, settings) stay in the inbox as processed.
/// </summary>
public sealed class SyncInboxProcessor(ICloudInboxProcessing store, ICloudTerminalStore terminals, TransferSyncHandler transfers, GadgetSyncHandler gadgets, ICloudGadgetStore gadgetStore,
    IAccountStore accounts, ITenantScope tenantScope, IClock clock, StoreChangeSignal changes)
{
    /// <summary>At most this many records per account and round, so one busy account can't hold up the others.</summary>
    public const int BatchSize = 200;

    private const int AccountsPerRound = 20;

    /// <returns>How many inbox rows were handled (processed or parked).</returns>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var handled = 0;
        foreach (var tenantId in await store.TenantsWithPendingAsync(AccountsPerRound, cancellationToken))
        {
            tenantScope.Enter(tenantId);
            handled += await RunAccountAsync(tenantId, cancellationToken);
        }

        return handled;
    }

    /// <summary>Records that carry stock movements or a reorder level: news for the devices of the same store only.</summary>
    private static readonly HashSet<string> StockEvents = new(StringComparer.Ordinal)
    {
        SalesEvents.SaleCompleted, SalesEvents.SaleVoided, ReturnHandler.ReturnCompleted, InventoryEvents.DocumentPosted, InventoryEvents.ReorderLevelSet,
        InventoryEvents.ExpirySaved, InventoryEvents.ExpiryWarningSet, StockTransferEvents.Sent, StockTransferEvents.Entry, GadgetEvents.Stock,
        PurchasingEvents.LedgerPosted, // what is still to pay of a delivery
    };

    /// <summary>Records the devices don't download at all.</summary>
    private static readonly HashSet<string> NotShared = new(StringComparer.Ordinal)
    {
        SyncEventTypes.TerminalState, CustomerEvents.TransactionPosted, ServiceEvents.Recorded, ServiceEvents.Voided,
        ExpenseEvents.Recorded, ExpenseEvents.Voided, CashEvents.ZReading,
    };

    private async Task<int> RunAccountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var stockOf = new HashSet<Guid>();
        var other = false;
        var pending = await store.NextPendingAsync(BatchSize, cancellationToken);
        foreach (var e in pending)
        {
            string? problem;
            try
            {
                problem = await ApplyAsync(e, cancellationToken);
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
            {
                problem = $"Unreadable record: {ex.Message}";
            }
            catch (DbException ex) when (IsRefusedRecord(ex.SqlState))
            {
                // The database refused this one record (a value that doesn't fit, or an id that belongs to another account).
                problem = $"The database refused this record ({ex.SqlState}).";
            }

            if (problem is null)
            {
                await store.MarkProcessedAsync(e.Id, clock.UtcNow, cancellationToken);
                if (StockEvents.Contains(e.EventType) && e.BranchId is { } branch)
                {
                    stockOf.Add(branch);
                }

                other |= e.EventType is StockTransferEvents.Sent or StockTransferEvents.Entry
                         || (!StockEvents.Contains(e.EventType) && !NotShared.Contains(e.EventType));
            }
            else
            {
                await store.MarkParkedAsync(e.Id, problem, clock.UtcNow, cancellationToken);
            }
        }

        changes.Notify(tenantId, stockOf, other); // after they are saved
        return pending.Count;
    }

    /// <summary>SQLSTATE class 22 (bad value), 23 (constraint) and 42501 (row-level security). Anything else, such as a lost connection, is retried.</summary>
    private static bool IsRefusedRecord(string? sqlState) =>
        sqlState is "42501" || (sqlState is { Length: 5 } && (sqlState.StartsWith("22", StringComparison.Ordinal) || sqlState.StartsWith("23", StringComparison.Ordinal)));

    /// <returns>null when applied; otherwise why it was parked.</returns>
    private async Task<string?> ApplyAsync(PendingInboxEvent e, CancellationToken ct)
    {
        if (e.TenantId is not { } tenantId || e.BranchId is not { } branchId)
        {
            return "Received without a device scope (sent before Sprint 10); requeue after checking the device.";
        }

        using var doc = JsonDocument.Parse(e.PayloadJson);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return "The record is not a JSON object.";
        }

        // Tenant and branch come from the device's token; the record must agree with them.
        if (Guid(root, "tenantId") is { } payloadTenant && payloadTenant != tenantId)
        {
            return "The record belongs to another account than the device that sent it.";
        }

        if (Guid(root, "branchId") is { } payloadBranch && payloadBranch != branchId)
        {
            return "The record belongs to another store than the device that sent it.";
        }

        switch (e.EventType)
        {
            case SalesEvents.SaleCompleted:
                await store.UpsertSaleAsync(new CloudSaleRow(
                    Guid(root, "id") ?? e.AggregateId,
                    tenantId,
                    branchId,
                    Guid(root, "deviceId") ?? e.SourceDeviceId,
                    Guid(root, "userId"),
                    Text(root, "number") ?? string.Empty,
                    Text(root, "invoiceNumber"),
                    Time(root, "occurredAt") ?? e.OccurredAt,
                    Amount(root, "gross"),
                    Amount(root, "lineDiscounts") + Amount(root, "saleDiscount") + Amount(root, "specialDiscounts"),
                    Amount(root, "total"),
                    Amount(root, "vat"),
                    Text(root, "orderType"),
                    root.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Array ? lines.GetArrayLength() : 0,
                    e.Id), ct);
                await store.SetSaleExtrasAsync(tenantId, Guid(root, "id") ?? e.AggregateId, branchId, Time(root, "occurredAt") ?? e.OccurredAt,
                    new CloudSaleExtras(
                        Amount(root, "specialDiscounts"),
                        Amount(root, "vatExemptions"),
                        Amount(root, "vatableSales"),
                        Amount(root, "vatExemptSales"),
                        Amount(root, "zeroRatedSales"),
                        Items(root, "lines").Sum(l => Amount(l, "costAmount")),
                        Guid(root, "customerId"),
                        Text(root, "channelName"),
                        Amount(root, "channelCommission"),
                        Int(root, "guestCount"),
                        Items(root, "payments").Select(p => new CloudPaymentRow(Int(p, "lineNumber") ?? 0, Text(p, "methodCode") ?? "?",
                            Text(p, "methodName") ?? Text(p, "methodCode") ?? "?", Amount(p, "amount"))).ToList(),
                        Text(root, "orderCode"),
                        Lines(root, "net")), ct);
                await SalespeopleAsync(tenantId, branchId, Guid(root, "id") ?? e.AggregateId, Time(root, "occurredAt") ?? e.OccurredAt, root, ct);
                await MovementsAsync(e, tenantId, branchId, root, ct);
                return null;

            case SalesEvents.SaleVoided:
                if (Guid(root, "saleId") is not { } saleId)
                {
                    return "The void does not say which sale it voids.";
                }

                await store.MarkSaleVoidedAsync(tenantId, saleId, Time(root, "occurredAt") ?? e.OccurredAt,
                    Text(root, "seriesNumber") ?? Text(root, "number"), ct);
                await MovementsAsync(e, tenantId, branchId, root, ct);
                return null;

            case ReturnHandler.ReturnCompleted:
                await store.AddReturnAsync(new CloudReturnRow(Guid(root, "id") ?? e.AggregateId, tenantId, branchId,
                    Guid(root, "deviceId") ?? e.SourceDeviceId, Guid(root, "saleId"), Text(root, "number") ?? string.Empty, Text(root, "seriesNumber"),
                    Amount(root, "total"), Amount(root, "vat"), Items(root, "lines").Sum(l => Amount(l, "costAmount")),
                    Time(root, "occurredAt") ?? e.OccurredAt, Lines(root, "amount")), ct);
                await MovementsAsync(e, tenantId, branchId, root, ct);
                return null;

            case InventoryEvents.DocumentPosted:
                await MovementsAsync(e, tenantId, branchId, root, ct);
                await DeliveryAsync(e, tenantId, branchId, root, ct);
                return null;

            case StockTransferEvents.Sent:
            case StockTransferEvents.Entry:
                if (await transfers.FileAsync(e, tenantId, branchId, ct) is { } setAside)
                {
                    return setAside;
                }

                await MovementsAsync(e, tenantId, branchId, root, ct);
                return null;

            case GadgetEvents.Serials:
            case GadgetEvents.Quotation:
            case GadgetEvents.Job:
            case GadgetEvents.Reservation:
            case GadgetEvents.Installment:
                return await gadgets.FileAsync(e, tenantId, branchId, ct);

            case GadgetEvents.Stock:
                await MovementsAsync(e, tenantId, branchId, root, ct);
                return null;

            case InventoryEvents.ReorderLevelSet:
                if (Guid(root, "productId") is not { } productId)
                {
                    return "The reorder level does not say which product it is for.";
                }

                await store.SetReorderLevelAsync(tenantId, branchId, productId, Service(root), Amount(root, "reorderLevel"), Long(root, "rowVersion"), e.ReceivedAt, ct);
                return null;

            case InventoryEvents.ExpirySaved:
                if (Guid(root, "productId") is not { } dated || Date(root, "expiresOn") is not { } expiresOn || Amount(root, "quantity") <= 0)
                {
                    return "The expiration date does not say which product, date and quantity it is for.";
                }

                await store.FileExpiryAsync(tenantId, branchId, new CloudExpiryRow(Guid(root, "id") ?? e.AggregateId, dated, Service(root), expiresOn, Amount(root, "quantity"),
                    Guid(root, "movementId"), Guid(root, "documentId"), Time(root, "createdAt") ?? e.OccurredAt, Time(root, "closedAt")), ct);
                return null;

            case InventoryEvents.ExpiryWarningSet:
                if (Int(root, "days") is not (>= 1 and <= ExpiryHandler.MaxWarnDays and var days))
                {
                    return "The number of days for the expiration warning is not right.";
                }

                await store.SetExpiryDaysAsync(tenantId, branchId, days, clock.UtcNow, ct);
                return null;

            case StoreModulesHandler.ModulesUpdated:
                if (root.TryGetProperty("choice", out var choice) && choice.ValueKind == JsonValueKind.Object)
                {
                    var services = (Bool(choice, "store") == true ? BusinessArea.Store : 0) | (Bool(choice, "food") == true ? BusinessArea.Carinderia : 0)
                        | (Bool(choice, "fastFood") == true ? BusinessArea.FastFood : 0) | (Bool(choice, "gadgets") == true ? BusinessArea.Gadgets : 0);
                    await store.SetServicesAsync(tenantId, branchId, services, e.OccurredAt, ct);
                }

                return null;

            case CatalogEvents.ProductCreated:
            case CatalogEvents.ProductUpdated:
                await FileAsync(e, tenantId, "product", root, null);
                await store.UpsertMasterAsync(new CloudMasterRow("product", Guid(root, "id") ?? e.AggregateId, tenantId, Long(root, "rowVersion"),
                    Text(root, "sku") ?? string.Empty, Text(root, "name") ?? string.Empty, Text(root, "type"), null, Guid(root, "baseUnitId"),
                    Guid(root, "categoryId"), 0, 0, Bool(root, "isActive") ?? true), ct);
                return null;

            case CatalogEvents.UnitUpserted:
                await FileAsync(e, tenantId, "unit", root, null);
                await store.UpsertMasterAsync(new CloudMasterRow("unit", Guid(root, "id") ?? e.AggregateId, tenantId, Long(root, "rowVersion"),
                    Text(root, "code") ?? string.Empty, Text(root, "name") ?? string.Empty, null, null, null, null, 0, 0, true), ct);
                return null;

            case CatalogEvents.CategoryUpserted:
                await FileAsync(e, tenantId, "category", root, null);
                await store.UpsertMasterAsync(new CloudMasterRow("category", Guid(root, "id") ?? e.AggregateId, tenantId, Long(root, "rowVersion"),
                    string.Empty, Text(root, "name") ?? string.Empty, null, null, null, null, 0, 0, true), ct);
                return null;

            case CatalogEvents.BrandUpserted:
                await FileAsync(e, tenantId, "brand", root, null);
                return null;

            case CatalogEvents.PriceListCreated:
                await FileAsync(e, tenantId, Service(root) is null ? "price_list" : MasterDataApplier.ServicePriceList, root, null);
                return null;

            case CatalogEvents.PriceSet:
                if (Guid(root, "productId") is not { } pricedProduct || Guid(root, "priceListId") is null || Guid(root, "unitId") is null)
                {
                    return "The price does not say which product, unit and price list it is for.";
                }

                await FileAsync(e, tenantId, Service(root) is null ? "price" : MasterDataApplier.ServicePrice, root, pricedProduct);
                return null;

            case SalesEvents.PriceBreaksSet:
                if (Guid(root, "productId") is not { } brokenProduct || Guid(root, "priceListId") is null || Guid(root, "unitId") is null)
                {
                    return "The quantity prices do not say which product, unit and price list they are for.";
                }

                // Append-only like prices: each change is its own record, and the newest effective date counts on every device.
                await store.FileMasterAsync(new CloudMasterIn(e.Id, tenantId, "price_breaks", e.Id, brokenProduct, 1, root.GetRawText(), e.SourceDeviceId,
                    clock.UtcNow), ct);
                return null;

            case CustomerEvents.CustomerSaved:
                await store.UpsertMasterAsync(new CloudMasterRow("customer", Guid(root, "id") ?? e.AggregateId, tenantId, Long(root, "rowVersion"),
                    Text(root, "code") ?? string.Empty, Text(root, "name") ?? string.Empty, Text(root, "phone"), Text(root, "status"), null, null,
                    Amount(root, "creditLimit"), Int(root, "termsDays") ?? 0, true), ct);
                await FileAsync(e, tenantId, "customer", root, null);
                return null;

            case PurchasingEvents.SupplierSaved:
                await store.UpsertMasterAsync(new CloudMasterRow("supplier", Guid(root, "id") ?? e.AggregateId, tenantId, Long(root, "rowVersion"),
                    Text(root, "code") ?? string.Empty, Text(root, "name") ?? string.Empty, null, Text(root, "status"), null, null, 0,
                    Int(root, "termsDays") ?? 0, true), ct);
                await FileAsync(e, tenantId, "supplier", root, null);
                return null;

            case SyncEventTypes.TerminalState:
            {
                // A device reports only its own numbering.
                if (Guid(root, "deviceId") != e.SourceDeviceId)
                {
                    return "The terminal numbers are for another device than the one that sent them.";
                }

                await terminals.SaveStateAsync(tenantId, branchId, e.SourceDeviceId, Long(root, "snapshotNo"), root.GetRawText(), clock.UtcNow, ct);
                return null;
            }

            case SyncEventTypes.BranchCreated:
            case SyncEventTypes.BranchUpdated:
                if (await StoreAsync(e, tenantId, root, ct) is { } refused)
                {
                    return refused;
                }

                await FileAsync(e, tenantId, "branch", root, null);
                return null;

            case SyncEventTypes.RoleCreated:
            case SyncEventTypes.RoleUpdated:
            {
                var roleId = Guid(root, "id") ?? e.AggregateId;
                if (Bool(root, "isSystem") == true && await store.CanonicalSystemRoleAsync(tenantId, roleId, Text(root, "code") ?? string.Empty, ct)
                        is { } canonical)
                {
                    var node = JsonNode.Parse(root.GetRawText())!.AsObject();
                    node["id"] = canonical;
                    await store.FileMasterAsync(new CloudMasterIn(e.Id, tenantId, "role", canonical, null, 1, node.ToJsonString(), e.SourceDeviceId,
                        clock.UtcNow, ContentOnly: true), ct);
                    return null;
                }

                await FileAsync(e, tenantId, "role", root, null);
                return null;
            }

            case SyncEventTypes.UserCreated:
            case SyncEventTypes.UserUpdated:
            {
                // Roles are filed under the server's id of each system role, so every device can map them to its own.
                var aliases = await store.RoleAliasesAsync(tenantId, ct);
                var node = JsonNode.Parse(root.GetRawText())!.AsObject();
                if (node["roles"] is JsonArray assigned)
                {
                    foreach (var a in assigned.OfType<JsonObject>())
                    {
                        if (System.Guid.TryParse(a["roleId"]?.GetValue<string>(), out var rid) && aliases.TryGetValue(rid, out var canonical))
                        {
                            a["roleId"] = canonical;
                        }
                    }
                }

                await store.FileMasterAsync(new CloudMasterIn(e.Id, tenantId, "user", Guid(root, "id") ?? e.AggregateId, null,
                    Math.Max(1, Long(root, "rowVersion")), node.ToJsonString(), e.SourceDeviceId, clock.UtcNow), ct);
                return null;
            }

            case CustomerEvents.TransactionPosted:
            case PurchasingEvents.LedgerPosted:
            {
                var customer = e.EventType == CustomerEvents.TransactionPosted;
                if (Guid(root, customer ? "customerId" : "supplierId") is not { } party)
                {
                    return "The ledger line does not say whose account it is.";
                }

                await store.AddLedgerLineAsync(customer ? "customer" : "supplier", new CloudLedgerRow(Guid(root, "id") ?? e.AggregateId, tenantId, branchId,
                    party, Text(root, "type") ?? string.Empty, Amount(root, "amount"), Date(root, "dueDate"), Text(root, "referenceNumber"),
                    Time(root, "occurredAt") ?? e.OccurredAt, Text(root, "referenceType") == "delivery" ? Guid(root, "referenceId") : null, Guid(root, "reversalOfId")), ct);
                return null;
            }

            case ServiceEvents.Recorded:
                await store.AddServiceAsync(new CloudServiceRow(Guid(root, "id") ?? e.AggregateId, tenantId, branchId,
                    Guid(root, "deviceId") ?? e.SourceDeviceId, Text(root, "number") ?? string.Empty, Text(root, "kind") ?? string.Empty,
                    Text(root, "providerName") ?? Text(root, "providerCode") ?? string.Empty, Amount(root, "amount"), Amount(root, "fee"),
                    Amount(root, "commission"), Time(root, "occurredAt") ?? e.OccurredAt), ct);
                return null;

            case ServiceEvents.Voided:
                await store.MarkServiceVoidedAsync(tenantId, Guid(root, "id") ?? e.AggregateId, Time(root, "voidedAt") ?? e.OccurredAt, ct);
                return null;

            case ServiceEvents.SettingsUpdated:
                // Each counter has its own setup until the owner saves one for all on the portal (docs/SPRINT-31.md); the portal reads these to start from.
                if (await store.HasMasterAsync(tenantId, ServiceSetupSync.Kind, tenantId, ct))
                {
                    await store.FileMasterAsync(new CloudMasterIn(e.Id, tenantId, ServiceSetupSync.Kind, tenantId, null, Long(root, "rowVersion"), root.GetRawText(),
                        e.SourceDeviceId, clock.UtcNow), ct);
                }

                return null;

            case SyncEventTypes.CounterSettings:
                // A counter speaks for itself only: the id comes from the device that sent it, not from the payload.
                await store.FileMasterAsync(new CloudMasterIn(e.Id, tenantId, Devices.CounterSettingsSync.Kind, e.SourceDeviceId, null, Long(root, "rowVersion"),
                    root.GetRawText(), e.SourceDeviceId, clock.UtcNow), ct);
                return null;

            case ExpenseEvents.Recorded:
                await store.AddExpenseAsync(new CloudExpenseRow(Guid(root, "id") ?? e.AggregateId, tenantId, branchId,
                    Guid(root, "deviceId") ?? e.SourceDeviceId, Text(root, "number") ?? string.Empty,
                    Date(root, "spentOn") ?? DateOnly.FromDateTime(e.OccurredAt.UtcDateTime), Text(root, "categoryName") ?? Text(root, "categoryCode") ?? "Other",
                    Text(root, "description"), Amount(root, "amount"), Text(root, "paidFrom") ?? string.Empty, Time(root, "occurredAt") ?? e.OccurredAt), ct);
                return null;

            case ExpenseEvents.Voided:
                await store.MarkExpenseVoidedAsync(tenantId, Guid(root, "id") ?? e.AggregateId, Time(root, "voidedAt") ?? e.OccurredAt, ct);
                return null;

            case CashEvents.ZReading:
                await store.AddZReadingAsync(new CloudZReadingRow(Guid(root, "id") ?? e.AggregateId, tenantId, branchId,
                    Guid(root, "deviceId") ?? e.SourceDeviceId, Long(root, "counter"),
                    Date(root, "businessDate") ?? DateOnly.FromDateTime(e.OccurredAt.UtcDateTime), Amount(root, "previousGrandTotal"),
                    Amount(root, "presentGrandTotal"), Amount(root, "net"), Time(root, "now") ?? e.OccurredAt), ct);
                return null;

            default:
                return null; // kept in the inbox; its own table comes with the screen that needs it
        }
    }

    /// <summary>Files a catalog record in the master store the devices download from (Step 3). Prices never change: version 1.</summary>
    /// <summary>
    /// A store added on a device becomes a store of the account, so a device can be linked to it and the portal lists it. The
    /// plan's store limit is checked here again: the device checks it too, but the server decides.
    /// </summary>
    private async Task<string?> StoreAsync(PendingInboxEvent e, Guid tenantId, JsonElement root, CancellationToken ct)
    {
        var id = Guid(root, "id") ?? e.AggregateId;
        if (Text(root, "code") is not { Length: > 0 } code || Text(root, "name") is not { Length: > 0 } name)
        {
            return "The store has no code or name.";
        }

        if (await store.OtherStoresIfNewAsync(tenantId, id, ct) is { } others
            && (await accounts.ForTenantAsync(tenantId, ct))?.Plan is { MaxStores: { } max } plan && others >= max)
        {
            return $"The {plan.Name} plan is for {max} {(max == 1 ? "branch" : "branches")}.";
        }

        await store.SaveStoreAsync(new CloudStoreRow(id, tenantId, code, name, Text(root, "address"),
            Text(root, "timeZone") ?? Domain.Organization.BusinessProfile.DefaultTimeZone, Text(root, "status") != "Inactive",
            Math.Max(1, Long(root, "rowVersion")), Time(root, "updatedAt") ?? clock.UtcNow), ct);
        return null;
    }

    private Task<MasterFileResult> FileAsync(PendingInboxEvent e, Guid tenantId, string kind, JsonElement root, Guid? parentId) =>
        store.FileMasterAsync(new CloudMasterIn(e.Id, tenantId, kind, Guid(root, "id") ?? e.AggregateId, parentId,
            kind is "price" or "price_list" or MasterDataApplier.ServicePrice or MasterDataApplier.ServicePriceList ? 1 : Math.Max(1, Long(root, "rowVersion")), root.GetRawText(), e.SourceDeviceId, clock.UtcNow));

    /// <summary>Who sold what on the sale (Sprint 14); nothing when nobody was tagged.</summary>
    private Task SalespeopleAsync(Guid tenantId, Guid branchId, Guid saleId, DateTimeOffset at, JsonElement root, CancellationToken ct)
    {
        var rows = Items(root, "lines").Where(l => Guid(l, "salespersonId") is not null).GroupBy(l => Guid(l, "salespersonId")!.Value)
            .Select(g => new CloudSalespersonRow(g.Key, Text(g.First(), "salespersonName") ?? "?", g.Sum(l => Amount(l, "quantity")),
                g.Sum(l => Amount(l, "net")), g.Sum(l => Amount(l, "costAmount")))).ToList();
        return rows.Count == 0 ? Task.CompletedTask : gadgetStore.SetSalespeopleAsync(tenantId, branchId, saleId, at, rows, ct);
    }

    /// <summary>Who delivered, and what it cost (docs/SPRINT-54.md).</summary>
    private Task DeliveryAsync(PendingInboxEvent e, Guid tenantId, Guid branchId, JsonElement root, CancellationToken ct)
    {
        if (Text(root, "type") != nameof(StockDocumentType.Delivery))
        {
            return Task.CompletedTask;
        }

        var at = Time(root, "postedAt") ?? e.OccurredAt;
        if (Guid(root, "reversalOfId") is { } original)
        {
            return store.CancelDeliveryAsync(tenantId, branchId, original, at, ct);
        }

        var lines = Items(root, "movements").ToList();
        var total = lines.Sum(m => decimal.Round(Amount(m, "quantityDelta") * Amount(m, "unitCost"), 2, MidpointRounding.AwayFromZero));
        return store.FileDeliveryAsync(tenantId, branchId, new CloudDeliveryRow(Guid(root, "id") ?? e.AggregateId, e.SourceDeviceId, Text(root, "number") ?? string.Empty,
            Text(root, "supplier"), Text(root, "reference"), Text(root, "notes"), Service(root), at, total, lines.Count, null), ct);
    }

    private Task MovementsAsync(PendingInboxEvent e, Guid tenantId, Guid branchId, JsonElement root, CancellationToken ct)
    {
        // Who did it and which document it belongs to stand on the record, not on each movement.
        var document = Guid(root, "transferId") ?? Guid(root, "jobId") ?? Guid(root, "id") ?? e.AggregateId;
        var user = Guid(root, "userId") ?? Guid(root, "postedBy") ?? Guid(root, "sentBy");
        var list = Items(root, "movements")
            .Where(m => Guid(m, "id") is not null && Guid(m, "productId") is not null)
            .Select(m => new CloudMovementRow(Guid(m, "id")!.Value, Guid(m, "productId")!.Value, Text(m, "type") ?? string.Empty,
                Amount(m, "quantityDelta"), Amount(m, "unitCost"), Time(m, "occurredAt") ?? e.OccurredAt, e.SourceDeviceId, user, Guid(m, "unitId"),
                m.TryGetProperty("quantityEntered", out _) ? Amount(m, "quantityEntered") : null, document, Text(m, "reason"), Guid(m, "reversalOfId"),
                Service(m)))
            .ToList();
        return list.Count == 0 ? Task.CompletedTask : store.AddMovementsAsync(tenantId, branchId, list, ct);
    }

    /// <summary>The lines that say which product they are for (every line an app writes does).</summary>
    private static List<CloudSaleLineRow> Lines(JsonElement root, string net) => Items(root, "lines")
        .Where(l => Guid(l, "productId") is not null && Int(l, "lineNumber") is not null)
        .Select(l => new CloudSaleLineRow(Int(l, "lineNumber")!.Value, Guid(l, "productId")!.Value, Text(l, "sku") ?? string.Empty,
            Text(l, "name") ?? string.Empty, Amount(l, "quantityInBase"), Amount(l, net), Amount(l, "vat"), Amount(l, "costAmount")))
        .ToList();

    /// <summary>The service a record is about (docs/SPRINT-39.md); null from an app before it, and the database then takes the product's own service.</summary>
    private static BusinessArea? Service(JsonElement root) =>
        Enum.TryParse<BusinessArea>(Text(root, "area"), out var area) && ServiceRules.IsOne(area) ? area : null;

    private static IEnumerable<JsonElement> Items(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    private static int? Int(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static long Long(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i) ? i : 0;

    private static bool? Bool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static DateOnly? Date(JsonElement root, string name) =>
        Text(root, name) is { Length: >= 10 } t && DateOnly.TryParseExact(t[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    private static Guid? Guid(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetGuid(out var g) ? g : null;

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static decimal Amount(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m;

    private static DateTimeOffset? Time(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var t) ? t.ToUniversalTime() : null;
}
