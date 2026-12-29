using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

/// <summary>
/// Asks every table of the model that can name the record, so a table added later is asked too: columns that point at it, and columns with free text or
/// JSON (held carts, open orders, records that wait). When in doubt the record stays.
/// </summary>
internal sealed class UnusedRecords(LocalDbContext db) : IUnusedRecords
{
    /// <summary>Rows that are part of a product and go with it. A stock balance only while it never moved.</summary>
    private static readonly string[] PartOfProduct = ["product_units", "product_barcodes", "product_prices", "product_price_breaks", "stock_balances"];

    /// <summary>What happened and what was sent are kept as they are; settings name no product, customer or supplier.</summary>
    private static readonly string[] NotAsked = ["audit_logs", "sync_outbox", "ejournal_entries", "app_settings"];

    public async Task<UnusedRecordResult> RemoveAsync(string kind, Guid id, CancellationToken cancellationToken = default)
    {
        var (type, table, column) = kind switch
        {
            "product" => (typeof(Product), "products", "product_id"),
            "category" => (typeof(Category), "categories", null),
            "brand" => (typeof(Brand), "brands", null),
            "customer" => (typeof(Customer), "customers", "customer_id"),
            "supplier" => (typeof(Supplier), "suppliers", (string?)"supplier_id"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a record that can be deleted."),
        };

        await db.SaveChangesAsync(cancellationToken); // what this unit of work changed so far counts too
        if (!await AnyAsync($"SELECT 1 FROM \"{table}\" WHERE \"id\" = @id", id, cancellationToken))
        {
            return UnusedRecordResult.NotHere;
        }

        foreach (var (at, name, isText) in Places(type, table, column))
        {
            if (kind == "product" && PartOfProduct.Contains(at))
            {
                if (at == "stock_balances" && await AnyAsync("SELECT 1 FROM \"stock_balances\" WHERE \"product_id\" = @id AND (\"movement_count\" <> 0 OR \"on_hand\" <> 0)", id,
                        cancellationToken))
                {
                    return UnusedRecordResult.InUse;
                }

                continue;
            }

            if (await AnyAsync(isText ? $"SELECT 1 FROM \"{at}\" WHERE \"{name}\" LIKE '%' || @text || '%'" : $"SELECT 1 FROM \"{at}\" WHERE \"{name}\" = @id", id,
                    cancellationToken))
            {
                return UnusedRecordResult.InUse;
            }
        }

        if (kind == "product")
        {
            foreach (var part in PartOfProduct)
            {
                await RunAsync($"DELETE FROM \"{part}\" WHERE \"product_id\" = @id", id, cancellationToken);
            }
        }

        await RunAsync($"DELETE FROM \"{table}\" WHERE \"id\" = @id", id, cancellationToken);
        db.ChangeTracker.Clear();
        return UnusedRecordResult.NotHere;
    }

    private HashSet<(string Table, string Column, bool IsText)> Places(Type type, string own, string? column)
    {
        var result = new HashSet<(string, string, bool)>();
        foreach (var entity in db.Model.GetEntityTypes())
        {
            if (StoreObjectIdentifier.Create(entity, StoreObjectType.Table) is not { } table || NotAsked.Contains(table.Name))
            {
                continue;
            }

            var pointing = entity.GetForeignKeys().Where(k => k.PrincipalEntityType.ClrType == type).SelectMany(k => k.Properties).ToHashSet();
            foreach (var p in entity.GetProperties())
            {
                if (p.GetColumnName(table) is not { } name)
                {
                    continue;
                }

                var clr = Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType;
                if (clr == typeof(Guid) && (pointing.Contains(p) || (column is not null && name.EndsWith(column, StringComparison.Ordinal))))
                {
                    result.Add((table.Name, name, false));
                }
                else if (column is not null && table.Name != own && clr == typeof(string) && p.GetMaxLength() is null)
                {
                    result.Add((table.Name, name, true));
                }
            }
        }

        return result;
    }

    private async Task<bool> AnyAsync(string sql, Guid id, CancellationToken ct)
    {
        var question = $"SELECT EXISTS ({sql}) AS \"Value\"";
        return (await db.Database.SqlQueryRaw<long>(question, Parameters(id)).ToListAsync(ct))[0] != 0;
    }

    private Task<int> RunAsync(string sql, Guid id, CancellationToken ct) => db.Database.ExecuteSqlRawAsync(sql, Parameters(id), ct);

    /// <summary>Table and column names come from the model; the id is always a parameter.</summary>
    private static object[] Parameters(Guid id) => [new SqliteParameter("@id", id), new SqliteParameter("@text", id.ToString("D"))];
}
