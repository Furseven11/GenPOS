using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <summary>
/// Inbox processing store (Sprint 10). Writes are idempotent: a sale is inserted only if missing, a void sets the void
/// columns only if still empty. All SQL values are parameters (interpolated SQL is parameterised).
/// </summary>
internal sealed class CloudInboxProcessing(CloudDbContext db) : ICloudInboxProcessing
{
    public const string Pending = "pending";
    public const string Processed = "processed";
    public const string Parked = "parked";

    public async Task<IReadOnlyList<Guid>> TenantsWithPendingAsync(int max, CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<Guid>($"SELECT t AS \"Value\" FROM sync.tenants_with_pending({max}) t").ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PendingInboxEvent>> NextPendingAsync(int max, CancellationToken cancellationToken = default) =>
        await db.SyncInbox.AsNoTracking()
            .Where(x => x.ProcessingStatus == Pending)
            .OrderBy(x => x.ReceivedAt).ThenBy(x => x.OccurredAt).ThenBy(x => x.Id)
            .Take(Math.Clamp(max, 1, 1000))
            .Select(x => new PendingInboxEvent(x.Id, x.TenantId, x.BranchId, x.SourceDeviceId, x.EventType, x.AggregateId, x.Payload,
                x.OccurredAt, x.ReceivedAt))
            .ToListAsync(cancellationToken);

    public Task MarkProcessedAsync(Guid inboxId, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        db.SyncInbox.Where(x => x.Id == inboxId).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.ProcessingStatus, Processed)
            .SetProperty(x => x.ProcessedAt, at)
            .SetProperty(x => x.Error, (string?)null), cancellationToken);

    public Task MarkParkedAsync(Guid inboxId, string error, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        db.SyncInbox.Where(x => x.Id == inboxId).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.ProcessingStatus, Parked)
            .SetProperty(x => x.ProcessedAt, at)
            .SetProperty(x => x.Error, error.Length <= 1000 ? error : error[..1000]), cancellationToken);

    public async Task UpsertSaleAsync(CloudSaleRow s, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(s);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO reporting.sales
                (id, tenant_id, branch_id, device_id, user_id, number, series_number, occurred_at, gross, discounts, total, vat,
                 order_type, line_count, inbox_event_id)
            VALUES
                ({s.Id}, {s.TenantId}, {s.BranchId}, {s.DeviceId}, {s.UserId}, {s.Number}, {s.SeriesNumber}, {s.OccurredAt}, {s.Gross},
                 {s.Discounts}, {s.Total}, {s.Vat}, {s.OrderType}, {s.LineCount}, {s.InboxEventId})
            ON CONFLICT (id) DO NOTHING
            """, cancellationToken);
    }

    public Task MarkSaleVoidedAsync(Guid tenantId, Guid saleId, DateTimeOffset voidedAt, string? voidNumber,
        CancellationToken cancellationToken = default) =>
        db.Sales.Where(x => x.Id == saleId && x.TenantId == tenantId && x.VoidedAt == null).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.VoidedAt, voidedAt)
            .SetProperty(x => x.VoidNumber, voidNumber), cancellationToken);

    public async Task SetSaleExtrasAsync(Guid tenantId, Guid saleId, Guid branchId, DateTimeOffset occurredAt, CloudSaleExtras x,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(x);
        // A sale never changes on the device, so writing the same values again is harmless (re-processing after an upgrade).
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE reporting.sales SET special_discounts = {x.SpecialDiscounts}, vat_exemptions = {x.VatExemptions},
                vatable_sales = {x.VatableSales}, vat_exempt_sales = {x.VatExemptSales}, zero_rated_sales = {x.ZeroRatedSales},
                cost_total = {x.CostTotal}, customer_id = {x.CustomerId}, channel_name = {x.ChannelName},
                channel_commission = {x.ChannelCommission}, guest_count = {x.GuestCount}, order_code = {Cut(x.OrderCode, 20)}
            WHERE id = {saleId} AND tenant_id = {tenantId}
            """, cancellationToken);
        foreach (var p in x.Payments)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reporting.sale_payments (sale_id, line_number, tenant_id, branch_id, method_code, method_name, amount, occurred_at)
                VALUES ({saleId}, {p.LineNumber}, {tenantId}, {branchId}, {Cut(p.MethodCode, 30)}, {Cut(p.MethodName, 60)}, {p.Amount}, {occurredAt})
                ON CONFLICT (sale_id, line_number) DO NOTHING
                """, cancellationToken);
        }

        foreach (var l in x.Lines)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reporting.sale_lines (tenant_id, sale_id, line_number, product_id, sku, name, quantity, net, vat, cost)
                VALUES ({tenantId}, {saleId}, {l.LineNumber}, {l.ProductId}, {Cut(l.Sku, 40)}, {Cut(l.Name, 200)}, {l.Quantity}, {l.Net}, {l.Vat}, {l.Cost})
                ON CONFLICT (tenant_id, sale_id, line_number) DO NOTHING
                """, cancellationToken);
        }
    }

    public async Task AddReturnAsync(CloudReturnRow r, CancellationToken cancellationToken = default)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO reporting.sale_returns (id, tenant_id, branch_id, device_id, sale_id, number, series_number, total, vat, cost_total, occurred_at)
            VALUES ({r.Id}, {r.TenantId}, {r.BranchId}, {r.DeviceId}, {r.SaleId}, {Cut(r.Number, 40)}, {r.SeriesNumber}, {r.Total}, {r.Vat},
                    {r.CostTotal}, {r.OccurredAt})
            ON CONFLICT (id) DO NOTHING
            """, cancellationToken);
        foreach (var l in r.Lines)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reporting.sale_return_lines (tenant_id, return_id, line_number, product_id, sku, quantity, net, vat, cost)
                VALUES ({r.TenantId}, {r.Id}, {l.LineNumber}, {l.ProductId}, {Cut(l.Sku, 40)}, {l.Quantity}, {l.Net}, {l.Vat}, {l.Cost})
                ON CONFLICT (tenant_id, return_id, line_number) DO NOTHING
                """, cancellationToken);
        }
    }

    public async Task AddMovementsAsync(Guid tenantId, Guid branchId, IReadOnlyList<CloudMovementRow> movements,
        CancellationToken cancellationToken = default)
    {
        foreach (var m in movements)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT reporting.file_stock_movement({m.Id}, {tenantId}, {branchId}, {m.ProductId}, {Cut(m.Type, 30)}, {m.QuantityDelta}, {m.UnitCost},
                    {m.OccurredAt}, {m.DeviceId}, {m.UserId}, {m.UnitId}, {m.QuantityEntered}, {m.DocumentId}, {Cut(m.Reason, 30)}, {m.ReversalOfId},
                    {(int?)m.Area}::int)
                """, cancellationToken);
        }

        foreach (var product in movements.Select(m => m.ProductId).Distinct())
        {
            await RestoreErasedAsync(tenantId, "product", product, cancellationToken);
        }
    }

    /// <summary>
    /// A counter used it while offline, before it heard that the owner deleted it (docs/SPRINT-28.md): it becomes one that is out of every list but
    /// keeps its records, on every device.
    /// </summary>
    private async Task RestoreErasedAsync(Guid tenantId, string kind, Guid id, CancellationToken ct)
    {
        var restored = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE sync.master_records SET row_version = row_version + 1, seq = nextval('sync.master_seq'),
                payload = payload || jsonb_build_object('erased', false, 'rowVersion', row_version + 1)
            WHERE tenant_id = {tenantId} AND kind = {kind} AND id = {id} AND payload->>'erased' = 'true'
            """, ct);
        if (restored == 0)
        {
            return;
        }

        if (kind == "customer")
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reporting.customers (id, tenant_id, code, name, phone, credit_limit, terms_days, status, row_version, deleted_at)
                SELECT id, tenant_id, left(coalesce(payload->>'code', ''), 20), left(coalesce(payload->>'name', '?'), 120), NULL, 0, 0, 'Inactive', row_version,
                    (payload->>'deletedAt')::timestamptz
                FROM sync.master_records WHERE tenant_id = {tenantId} AND kind = 'customer' AND id = {id}
                ON CONFLICT (id) DO NOTHING
                """, ct);
        }
        else if (kind == "supplier")
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reporting.suppliers (id, tenant_id, code, name, terms_days, status, row_version, deleted_at)
                SELECT id, tenant_id, left(coalesce(payload->>'code', ''), 20), left(coalesce(payload->>'name', '?'), 120), 0, 'Inactive', row_version,
                    (payload->>'deletedAt')::timestamptz
                FROM sync.master_records WHERE tenant_id = {tenantId} AND kind = 'supplier' AND id = {id}
                ON CONFLICT (id) DO NOTHING
                """, ct);
        }
    }

    public Task FileExpiryAsync(Guid tenantId, Guid branchId, CloudExpiryRow x, CancellationToken cancellationToken = default) =>
        CloudExpiries.FileAsync(db, tenantId, branchId, x, cancellationToken);

    public Task SetExpiryDaysAsync(Guid tenantId, Guid branchId, int days, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        CloudExpiries.SetDaysAsync(db, tenantId, branchId, days, at, cancellationToken);

    public Task FileDeliveryAsync(Guid tenantId, Guid branchId, CloudDeliveryRow delivery, CancellationToken cancellationToken = default) =>
        CloudDeliveries.FileAsync(db, tenantId, branchId, delivery, cancellationToken);

    public Task CancelDeliveryAsync(Guid tenantId, Guid branchId, Guid deliveryId, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        CloudDeliveries.CancelAsync(db, tenantId, branchId, deliveryId, at, cancellationToken);

    public Task SetReorderLevelAsync(Guid tenantId, Guid branchId, Guid productId, BusinessArea? area, decimal level, long rowVersion, DateTimeOffset receivedAt,
        CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT reporting.file_stock_level({tenantId}, {branchId}, {productId}, {level}, {rowVersion}, {receivedAt}, {(int?)area}::int)", cancellationToken);

    public Task SetServicesAsync(Guid tenantId, Guid branchId, BusinessArea areas, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO reporting.store_services AS s (tenant_id, branch_id, areas, updated_at) VALUES ({tenantId}, {branchId}, {(int)areas}, {at})
            ON CONFLICT (tenant_id, branch_id) DO UPDATE SET areas = excluded.areas, updated_at = excluded.updated_at WHERE s.updated_at <= excluded.updated_at
            """, cancellationToken);

    public Task UpsertMasterAsync(CloudMasterRow r, CancellationToken cancellationToken = default) => InTransactionAsync(async () =>
    {
        // The owner deleted it: a counter that still sends it does not bring it back (docs/SPRINT-28.md).
        if (await IsDeletedAsync(r.TenantId, r.Kind, r.Id, cancellationToken))
        {
            return false;
        }

        if (r is { Kind: "product", Ref2: { } category } && await IsDeletedAsync(r.TenantId, "category", category, cancellationToken))
        {
            r = r with { Ref2 = null };
        }

        await UpsertMasterAsync(db, r, cancellationToken);
        return true;
    }, cancellationToken);

    /// <summary>Holds the record until the end of the transaction, so that a delete at the same moment waits for it.</summary>
    private async Task<bool> IsDeletedAsync(Guid tenantId, string kind, Guid id, CancellationToken ct) =>
        (await db.Database.SqlQuery<bool>($"""
            SELECT payload ->> 'deletedAt' IS NOT NULL AS "Value" FROM sync.master_records WHERE tenant_id = {tenantId} AND kind = {kind} AND id = {id} FOR SHARE
            """).ToListAsync(ct)).FirstOrDefault();

    private async Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        try
        {
            var result = await work();
            if (own is not null)
            {
                await own.CommitAsync(cancellationToken);
            }

            return result;
        }
        finally
        {
            if (own is not null)
            {
                await own.DisposeAsync();
            }
        }
    }

    /// <summary>The portal files its own changes the same way.</summary>
    internal static Task UpsertMasterAsync(CloudDbContext db, CloudMasterRow r, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(r);
        // The highest row_version wins; a row is never moved to another business (the WHERE checks tenant_id too).
        return r.Kind switch
        {
            "product" => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reporting.products (id, tenant_id, sku, name, type, base_unit_id, category_id, is_active, row_version)
                VALUES ({r.Id}, {r.TenantId}, {Cut(r.Code, 40)}, {Cut(r.Name, 200)}, {Cut(r.Extra1 ?? "Goods", 20)}, {r.Ref1}, {r.Ref2}, {r.Flag}, {r.RowVersion})
                ON CONFLICT (id) DO UPDATE SET sku = EXCLUDED.sku, name = EXCLUDED.name, type = EXCLUDED.type, base_unit_id = EXCLUDED.base_unit_id,
                    category_id = EXCLUDED.category_id, is_active = EXCLUDED.is_active, row_version = EXCLUDED.row_version
                WHERE reporting.products.tenant_id = EXCLUDED.tenant_id AND reporting.products.row_version <= EXCLUDED.row_version
                """, cancellationToken),
            "unit" => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reporting.units (id, tenant_id, code, name, row_version)
                VALUES ({r.Id}, {r.TenantId}, {Cut(r.Code, 20)}, {Cut(r.Name, 60)}, {r.RowVersion})
                ON CONFLICT (id) DO UPDATE SET code = EXCLUDED.code, name = EXCLUDED.name, row_version = EXCLUDED.row_version
                WHERE reporting.units.tenant_id = EXCLUDED.tenant_id AND reporting.units.row_version <= EXCLUDED.row_version
                """, cancellationToken),
            "category" => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reporting.categories (id, tenant_id, name, row_version)
                VALUES ({r.Id}, {r.TenantId}, {Cut(r.Name, 100)}, {r.RowVersion})
                ON CONFLICT (id) DO UPDATE SET name = EXCLUDED.name, row_version = EXCLUDED.row_version
                WHERE reporting.categories.tenant_id = EXCLUDED.tenant_id AND reporting.categories.row_version <= EXCLUDED.row_version
                """, cancellationToken),
            "customer" => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reporting.customers (id, tenant_id, code, name, phone, credit_limit, terms_days, status, row_version)
                VALUES ({r.Id}, {r.TenantId}, {Cut(r.Code, 20)}, {Cut(r.Name, 120)}, {Cut(r.Extra1, 30)}, {r.Number1}, {r.Number2},
                        {Cut(r.Extra2 ?? "Active", 20)}, {r.RowVersion})
                ON CONFLICT (id) DO UPDATE SET code = EXCLUDED.code, name = EXCLUDED.name, phone = EXCLUDED.phone, credit_limit = EXCLUDED.credit_limit,
                    terms_days = EXCLUDED.terms_days, status = EXCLUDED.status, row_version = EXCLUDED.row_version
                WHERE reporting.customers.tenant_id = EXCLUDED.tenant_id AND reporting.customers.row_version <= EXCLUDED.row_version
                """, cancellationToken),
            "supplier" => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reporting.suppliers (id, tenant_id, code, name, terms_days, status, row_version)
                VALUES ({r.Id}, {r.TenantId}, {Cut(r.Code, 20)}, {Cut(r.Name, 120)}, {r.Number2}, {Cut(r.Extra2 ?? "Active", 20)}, {r.RowVersion})
                ON CONFLICT (id) DO UPDATE SET code = EXCLUDED.code, name = EXCLUDED.name, terms_days = EXCLUDED.terms_days, status = EXCLUDED.status,
                    row_version = EXCLUDED.row_version
                WHERE reporting.suppliers.tenant_id = EXCLUDED.tenant_id AND reporting.suppliers.row_version <= EXCLUDED.row_version
                """, cancellationToken),
            _ => throw new InvalidOperationException("Unknown master data kind " + r.Kind),
        };
    }

    public async Task AddLedgerLineAsync(string kind, CloudLedgerRow r, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        await FileLedgerLineAsync(kind, r, cancellationToken);
        if (kind == "supplier")
        {
            await CloudDeliveries.SettleAsync(db, r.TenantId, r.BranchId, r.PartyId, cancellationToken);
        }

        await RestoreErasedAsync(r.TenantId, kind, r.PartyId, cancellationToken);
    }

    private Task FileLedgerLineAsync(string kind, CloudLedgerRow r, CancellationToken cancellationToken) => kind switch
    {
        "customer" => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO reporting.customer_ledger (id, tenant_id, branch_id, customer_id, type, amount, due_date, reference_number, occurred_at)
            VALUES ({r.Id}, {r.TenantId}, {r.BranchId}, {r.PartyId}, {Cut(r.Type, 30)}, {r.Amount}, {r.DueDate}, {Cut(r.ReferenceNumber, 40)}, {r.OccurredAt})
            ON CONFLICT (id) DO NOTHING
            """, cancellationToken),
        "supplier" => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO reporting.supplier_ledger (id, tenant_id, branch_id, supplier_id, type, amount, due_date, reference_number, occurred_at, document_id, reversal_of_id)
            VALUES ({r.Id}, {r.TenantId}, {r.BranchId}, {r.PartyId}, {Cut(r.Type, 30)}, {r.Amount}, {r.DueDate}, {Cut(r.ReferenceNumber, 40)}, {r.OccurredAt},
                    {r.DocumentId}::uuid, (SELECT {r.ReversalOfId}::uuid WHERE NOT EXISTS (SELECT 1 FROM reporting.supplier_ledger o WHERE o.reversal_of_id = {r.ReversalOfId}::uuid)))
            ON CONFLICT (id) DO NOTHING
            """, cancellationToken),
        _ => throw new InvalidOperationException("Unknown ledger kind " + kind),
    };

    public Task AddServiceAsync(CloudServiceRow r, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO reporting.services (id, tenant_id, branch_id, device_id, number, kind, provider_name, amount, fee, commission, occurred_at)
            VALUES ({r.Id}, {r.TenantId}, {r.BranchId}, {r.DeviceId}, {Cut(r.Number, 40)}, {Cut(r.Kind, 30)}, {Cut(r.ProviderName, 80)}, {r.Amount},
                    {r.Fee}, {r.Commission}, {r.OccurredAt})
            ON CONFLICT (id) DO NOTHING
            """, cancellationToken);

    public Task MarkServiceVoidedAsync(Guid tenantId, Guid id, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        db.Services.Where(x => x.Id == id && x.TenantId == tenantId && x.VoidedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.VoidedAt, at), cancellationToken);

    public Task AddExpenseAsync(CloudExpenseRow r, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO reporting.expenses (id, tenant_id, branch_id, device_id, number, spent_on, category_name, description, amount, paid_from, occurred_at)
            VALUES ({r.Id}, {r.TenantId}, {r.BranchId}, {r.DeviceId}, {Cut(r.Number, 40)}, {r.SpentOn}, {Cut(r.CategoryName, 80)}, {Cut(r.Description, 200)},
                    {r.Amount}, {Cut(r.PaidFrom, 20)}, {r.OccurredAt})
            ON CONFLICT (id) DO NOTHING
            """, cancellationToken);

    public Task MarkExpenseVoidedAsync(Guid tenantId, Guid id, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        db.Expenses.Where(x => x.Id == id && x.TenantId == tenantId && x.VoidedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.VoidedAt, at), cancellationToken);

    public Task AddZReadingAsync(CloudZReadingRow r, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO reporting.z_readings (id, tenant_id, branch_id, device_id, z_counter, business_date, previous_grand_total, present_grand_total,
                net, occurred_at)
            VALUES ({r.Id}, {r.TenantId}, {r.BranchId}, {r.DeviceId}, {r.ZCounter}, {r.BusinessDate}, {r.PreviousGrandTotal}, {r.PresentGrandTotal},
                    {r.Net}, {r.OccurredAt})
            ON CONFLICT (id) DO NOTHING
            """, cancellationToken);

    private sealed record MasterState(long RowVersion, bool Same, bool Deleted);

    public async Task<int?> OtherStoresIfNewAsync(Guid tenantId, Guid branchId, CancellationToken cancellationToken = default)
    {
        var stores = await db.Branches.AsNoTracking().Where(b => b.TenantId == tenantId).Select(b => new { b.Id, b.Status }).ToListAsync(cancellationToken);
        return stores.Any(b => b.Id == branchId) ? null : stores.Count(b => b.Status == Domain.Organization.BranchStatus.Active);
    }

    public Task SaveStoreAsync(CloudStoreRow store, CancellationToken cancellationToken = default) => SaveStoreAsync(db, store, cancellationToken);

    internal static Task SaveStoreAsync(CloudDbContext db, CloudStoreRow store, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var status = (store.Active ? Domain.Organization.BranchStatus.Active : Domain.Organization.BranchStatus.Inactive).ToString();
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO organization.branches (id, tenant_id, code, name, address, time_zone, status, created_at, updated_at, row_version)
            VALUES ({store.Id}, {store.TenantId}, {store.Code}, {store.Name}, {store.Address}, {store.TimeZone}, {status}, {store.At}, {store.At}, {store.RowVersion})
            ON CONFLICT (id) DO UPDATE SET code = excluded.code, name = excluded.name, address = excluded.address, time_zone = excluded.time_zone,
                status = excluded.status, updated_at = excluded.updated_at, row_version = excluded.row_version
            WHERE branches.tenant_id = excluded.tenant_id AND branches.row_version < excluded.row_version
            """, cancellationToken);
    }

    public Task<bool> HasMasterAsync(Guid tenantId, string kind, Guid id, CancellationToken cancellationToken = default) =>
        db.MasterRecords.AnyAsync(m => m.TenantId == tenantId && m.Kind == kind && m.Id == id, cancellationToken);

    public Task<MasterFileResult> FileMasterAsync(CloudMasterIn r, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        return InTransactionAsync(async () =>
        {
            var result = await FileMasterCoreAsync(r, cancellationToken);
            if (result is MasterFileResult.Inserted or MasterFileResult.Updated)
            {
                foreach (var (field, kind) in r.Kind switch
                {
                    "product" => [("categoryId", "category"), ("brandId", "brand")],
                    "category" => [("parentId", "category")],
                    _ => Array.Empty<(string, string)>(),
                })
                {
                    await DropDeletedLinkAsync(r, field, kind, cancellationToken);
                }
            }

            return result;
        }, cancellationToken);
    }

    /// <summary>A counter may still choose a category or brand that the owner just deleted; no other device could follow that (docs/SPRINT-28.md).</summary>
    private Task DropDeletedLinkAsync(CloudMasterIn r, string field, string kind, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE sync.master_records m SET row_version = m.row_version + 1, seq = nextval('sync.master_seq'),
                payload = m.payload || jsonb_build_object({field}::text, NULL, 'rowVersion', m.row_version + 1)
            WHERE m.tenant_id = {r.TenantId} AND m.kind = {r.Kind} AND m.id = {r.Id} AND EXISTS (
                SELECT 1 FROM sync.master_records d WHERE d.tenant_id = m.tenant_id AND d.kind = {kind} AND d.id::text = lower(m.payload->>{field}::text)
                    AND d.payload->>'deletedAt' IS NOT NULL)
            """, ct);

    public async Task<Guid?> CanonicalSystemRoleAsync(Guid tenantId, Guid roleId, string code, CancellationToken cancellationToken = default)
    {
        var known = await db.Database.SqlQuery<Guid>($"""
            SELECT canonical_id AS "Value" FROM sync.master_aliases WHERE tenant_id = {tenantId} AND kind = 'role' AND alias_id = {roleId}
            """).ToListAsync(cancellationToken);
        if (known.Count > 0)
        {
            return known[0];
        }

        var first = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM sync.master_records
            WHERE tenant_id = {tenantId} AND kind = 'role' AND id <> {roleId}
              AND upper(payload->>'code') = upper({code}) AND (payload->>'isSystem')::boolean
            ORDER BY seq LIMIT 1
            """).ToListAsync(cancellationToken);
        if (first.Count == 0)
        {
            return null;
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sync.master_aliases (tenant_id, kind, alias_id, canonical_id) VALUES ({tenantId}, 'role', {roleId}, {first[0]})
            ON CONFLICT DO NOTHING
            """, cancellationToken);
        return first[0];
    }

    public async Task<IReadOnlyDictionary<Guid, Guid>> RoleAliasesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        (await db.Database.SqlQuery<RoleAliasRow>($"""
            SELECT alias_id, canonical_id FROM sync.master_aliases WHERE tenant_id = {tenantId} AND kind = 'role'
            """).ToListAsync(cancellationToken)).ToDictionary(a => a.AliasId, a => a.CanonicalId);

    private sealed record RoleAliasRow(Guid AliasId, Guid CanonicalId);

    private async Task<MasterFileResult> FileMasterCoreAsync(CloudMasterIn r, CancellationToken ct)
    {
        // Each inbox event is filed once, so a requeued older event can't be mistaken for a conflict.
        var first = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sync.master_filed_events (inbox_id, filed_at) VALUES ({r.InboxId}, {r.At}) ON CONFLICT (inbox_id) DO NOTHING
            """, ct);
        if (first == 0)
        {
            return MasterFileResult.Unchanged;
        }

        // A price of a product that the owner deleted completely: no device has the product any more.
        if (r is { Kind: "price" or "price_breaks", ParentId: { } product } && (await db.Database.SqlQuery<bool>($"""
            SELECT payload->>'erased' = 'true' AS "Value" FROM sync.master_records WHERE tenant_id = {r.TenantId} AND kind = 'product' AND id = {product}
                AND payload->>'erased' IS NOT NULL
            """).ToListAsync(ct)).FirstOrDefault())
        {
            return MasterFileResult.Unchanged;
        }

        r = r with { PayloadJson = await KeepBranchesAsync(r, ct) };
        var inserted = r.ContentOnly ? 0 : await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sync.master_records (tenant_id, kind, id, parent_id, row_version, payload, updated_at, origin, origin_device_id)
            VALUES ({r.TenantId}, {r.Kind}, {r.Id}, {r.ParentId}, {r.RowVersion}, {r.PayloadJson}::jsonb, {r.At}, 'device', {r.DeviceId})
            ON CONFLICT (tenant_id, kind, id) DO NOTHING
            """, ct);
        if (inserted == 1)
        {
            return MasterFileResult.Inserted;
        }

        var state = (await db.Database.SqlQuery<MasterState>($"""
            SELECT row_version,
                payload - 'id' - 'rowVersion' - 'updatedAt' = {r.PayloadJson}::jsonb - 'id' - 'rowVersion' - 'updatedAt' AS same,
                payload->>'deletedAt' IS NOT NULL AS deleted
            FROM sync.master_records WHERE tenant_id = {r.TenantId} AND kind = {r.Kind} AND id = {r.Id}
            FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();
        if (state is null)
        {
            return MasterFileResult.Unchanged; // content-only copy of a record the server no longer has: nothing to compare
        }

        if (!r.ContentOnly && r.RowVersion > state.RowVersion && !state.Deleted)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE sync.master_records SET row_version = {r.RowVersion}, payload = {r.PayloadJson}::jsonb, parent_id = {r.ParentId},
                    seq = nextval('sync.master_seq'), updated_at = {r.At}, origin = 'device', origin_device_id = {r.DeviceId}, origin_user_id = NULL
                WHERE tenant_id = {r.TenantId} AND kind = {r.Kind} AND id = {r.Id}
                """, ct);
            return MasterFileResult.Updated;
        }

        if (state.Same)
        {
            return MasterFileResult.Unchanged;
        }

        // Server wins: keep its content, lift its version above the device's so the device takes it, and log the loser.
        var winning = Math.Max(state.RowVersion, r.RowVersion) + 1;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sync.master_conflicts (id, tenant_id, kind, record_id, device_id, device_version, server_version, device_payload, at)
            VALUES ({Guid.CreateVersion7()}, {r.TenantId}, {r.Kind}, {r.Id}, {r.DeviceId}, {r.RowVersion}, {winning}, {r.PayloadJson}::jsonb, {r.At})
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE sync.master_records SET row_version = {winning}, seq = nextval('sync.master_seq'), updated_at = {r.At}
            WHERE tenant_id = {r.TenantId} AND kind = {r.Kind} AND id = {r.Id}
            """, ct);
        return MasterFileResult.Conflict;
    }

    /// <summary>
    /// Which branches sell a product is chosen on the portal only (docs/SPRINT-44.md). A counter sends a product without it, or with what it knew
    /// before, so the server's own stays.
    /// </summary>
    private async Task<string> KeepBranchesAsync(CloudMasterIn r, CancellationToken ct)
    {
        if (r.Kind != "product")
        {
            return r.PayloadJson;
        }

        var kept = await db.Database.SqlQuery<string>($"""
            SELECT CASE WHEN jsonb_exists(payload, 'soldAt') THEN jsonb_build_object('soldAt', payload->'soldAt') ELSE jsonb_build_object() END::text AS "Value" FROM sync.master_records
            WHERE tenant_id = {r.TenantId} AND kind = 'product' AND id = {r.Id} FOR UPDATE
            """).ToListAsync(ct);
        if (kept.Count == 0 || JsonNode.Parse(r.PayloadJson) is not JsonObject payload)
        {
            return r.PayloadJson;
        }

        payload.Remove("soldAt");
        foreach (var (name, value) in JsonNode.Parse(kept[0])!.AsObject())
        {
            payload[name] = value?.DeepClone();
        }

        return payload.ToJsonString();
    }

    private static string? Cut(string? text, int max) => text is null || text.Length <= max ? text : text[..max];

    public async Task<IReadOnlyList<ParkedInboxEvent>> ListParkedAsync(int max, CancellationToken cancellationToken = default) =>
        await db.SyncInbox.AsNoTracking()
            .Where(x => x.ProcessingStatus == Parked)
            .OrderByDescending(x => x.ReceivedAt)
            .Take(Math.Clamp(max, 1, 500))
            .Select(x => new ParkedInboxEvent(x.Id, x.SourceDeviceId, x.EventType, x.AggregateId, x.ReceivedAt, x.Error))
            .ToListAsync(cancellationToken);

    public Task<int> RequeueParkedAsync(CancellationToken cancellationToken = default) =>
        db.SyncInbox.Where(x => x.ProcessingStatus == Parked).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.ProcessingStatus, Pending)
            .SetProperty(x => x.ProcessedAt, (DateTimeOffset?)null), cancellationToken);

    public async Task<IReadOnlyList<DeviceSyncSummary>> DeviceSummaryAsync(CancellationToken cancellationToken = default)
    {
        var counts = await db.SyncInbox.AsNoTracking()
            .GroupBy(x => x.SourceDeviceId)
            .Select(g => new
            {
                DeviceId = g.Key,
                Last = g.Max(x => x.ReceivedAt),
                Pending = g.Count(x => x.ProcessingStatus == Pending),
                Processed = g.Count(x => x.ProcessingStatus == Processed),
                Parked = g.Count(x => x.ProcessingStatus == Parked),
            })
            .ToListAsync(cancellationToken);
        var devices = await db.Devices.AsNoTracking().Select(d => new { d.Id, d.DeviceName, d.TenantId }).ToListAsync(cancellationToken);
        var byId = devices.ToDictionary(d => d.Id);
        return devices.Select(d => d.Id).Union(counts.Select(c => c.DeviceId))
            .Select(id =>
            {
                var c = counts.FirstOrDefault(x => x.DeviceId == id);
                var d = byId.GetValueOrDefault(id);
                return new DeviceSyncSummary(id, d?.DeviceName, d?.TenantId, c?.Last, c?.Pending ?? 0, c?.Processed ?? 0, c?.Parked ?? 0);
            })
            .OrderBy(x => x.DeviceName)
            .ToList();
    }
}
