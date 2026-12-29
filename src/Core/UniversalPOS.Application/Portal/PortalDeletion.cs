using System.Globalization;
using System.Text.Json.Nodes;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;

namespace UniversalPOS.Application.Portal;

public enum PortalDeleteKind
{
    Product = 1,
    Category = 2,
    Brand = 3,
    Customer = 4,
    Supplier = 5,
}

/// <summary>What deleting would do, shown before the owner confirms.</summary>
/// <param name="Code">SKU, or the code of a customer or supplier.</param>
/// <param name="Completely">Nothing ever used it: it goes from the database and every counter. Otherwise its old records stay.</param>
/// <param name="OnHand">Products: what is left in all branches.</param>
/// <param name="Balance">What a customer still owes, or what is still owed to a supplier.</param>
/// <param name="Products">Categories and brands: how many products lose it.</param>
/// <param name="Children">Categories: how many sub-categories move up.</param>
public sealed record PortalDeletePreview(Guid Id, long RowVersion, string Name, string? Code, bool Completely, decimal OnHand, decimal Balance, int Products, int Children);

/// <summary>
/// Deletes a product, category, brand, customer or supplier (docs/SPRINT-28.md). One that nothing ever used is erased. One with sales, stock or a balance
/// can't be (docs/COMPLIANCE-PH.md): it leaves every list and can't be sold, and its old records stay. In both cases a note stays in the master store that
/// every counter downloads, so that a counter that was offline can't bring it back.
/// </summary>
public sealed class PortalDeletionHandler(IPortalCatalogStore store, IPortalAuditLog audit, IClock clock, IAccountStore accounts)
{
    public async Task<PortalDeletePreview> PreviewAsync(PortalActor actor, PortalDeleteKind kind, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return (await LookAsync(actor, kind, id, ct)).Preview;
    }

    /// <param name="completely">What the owner was told would happen. When that is no longer so, nothing is deleted and they are asked again.</param>
    public async Task DeleteAsync(PortalActor actor, PortalDeleteKind kind, Guid id, long rowVersion, bool completely, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var (preview, record, linked) = await LookAsync(actor, kind, id, ct);
        if (preview.RowVersion != rowVersion || preview.Completely != completely)
        {
            throw new PortalCatalogException("This changed on a counter since you opened the page. Read what will happen now, then confirm again.");
        }

        var now = clock.UtcNow;
        var mark = new PortalMasterWrite(Word(kind), id, null, record.RowVersion, record.RowVersion + 1, Mark(kind, record, completely, now).ToJsonString());
        if (!await store.DeleteAsync(actor.TenantId, actor.UserId, mark, completely, linked.Select(l => Unlink(l.Kind, l.Field, l.Record, l.To, now)).ToList(), now, ct))
        {
            throw new PortalCatalogException("Something changed on a counter at the same moment. Read what will happen now, then confirm again.");
        }

        // People by their code only, as everywhere in the log.
        var what = kind is PortalDeleteKind.Customer or PortalDeleteKind.Supplier ? preview.Code : $"{preview.Code} {preview.Name}".Trim();
        await audit.WriteAsync(actor.TenantId, actor.UserId, Word(kind) + ".deleted",
            string.Create(CultureInfo.InvariantCulture, $"{what}, {(completely ? "completely" : "old records kept")}"
                + $"{(preview.Products > 0 ? $", {preview.Products} products without it" : string.Empty)}"), ct);
    }

    private sealed record Link(string Kind, string Field, PortalMasterRecord Record, string? To);

    private async Task<(PortalDeletePreview Preview, PortalMasterRecord Record, IReadOnlyList<Link> Linked)> LookAsync(PortalActor actor, PortalDeleteKind kind, Guid id,
        CancellationToken ct)
    {
        var tenant = actor.TenantId;
        var word = Word(kind);
        var record = await store.MasterAsync(tenant, word, id, ct) ?? throw new PortalNotFoundException($"This {word} is not in your business.");
        var p = JsonNode.Parse(record.PayloadJson)!.AsObject();
        var linked = new List<Link>();
        var (products, children) = (0, 0);
        if (kind is PortalDeleteKind.Category or PortalDeleteKind.Brand)
        {
            var field = PortalGroupsHandler.Field(kind == PortalDeleteKind.Category ? PortalGroupKind.Category : PortalGroupKind.Brand);
            var shown = Naming(await store.MasterAsync(tenant, "product", ct), field, id).ToList();
            products = shown.Count;
            linked.AddRange(shown.Concat(Naming(await store.DeletedAsync(tenant, "product", ct), field, id)).Select(r => new Link("product", field, r, null)));
            if (kind == PortalDeleteKind.Category)
            {
                var under = Naming(await store.MasterAsync(tenant, "category", ct), "parentId", id).ToList();
                children = under.Count;
                linked.AddRange(under.Select(r => new Link("category", "parentId", r, Text(p, "parentId"))));
            }
        }

        var use = await store.UseAsync(tenant, word, id, ct);
        var balance = kind is PortalDeleteKind.Customer or PortalDeleteKind.Supplier ? (await store.BalancesAsync(tenant, word, id, ct)).Sum(b => b.Balance) : 0;
        return (new PortalDeletePreview(id, record.RowVersion, Text(p, "name") ?? "?", Text(p, "sku") ?? Text(p, "code"), !use.Used, use.OnHand, balance, products, children),
            record, linked);
    }

    private static IEnumerable<PortalMasterRecord> Naming(IEnumerable<PortalMasterRecord> records, string field, Guid id) =>
        records.Where(r => Guid.TryParse(Text(JsonNode.Parse(r.PayloadJson)!.AsObject(), field), out var value) && value == id);

    private static PortalMasterWrite Unlink(string kind, string field, PortalMasterRecord r, string? to, DateTimeOffset now)
    {
        var p = JsonNode.Parse(r.PayloadJson)!.AsObject();
        p[field] = to;
        p["rowVersion"] = r.RowVersion + 1;
        p["updatedAt"] = now;
        return new PortalMasterWrite(kind, r.Id, null, r.RowVersion, r.RowVersion + 1, p.ToJsonString());
    }

    /// <summary>
    /// What stays in place of the record. Counters with an app that doesn't know about deleting read it as switched off, so it still says what they need;
    /// barcodes are free again, and when nothing used it, the SKU too, and of a person only the code and name are left.
    /// </summary>
    private static JsonObject Mark(PortalDeleteKind kind, PortalMasterRecord record, bool completely, DateTimeOffset now)
    {
        var p = JsonNode.Parse(record.PayloadJson)!.AsObject();
        p["deletedAt"] = now;
        p["erased"] = completely;
        p["rowVersion"] = record.RowVersion + 1;
        p["updatedAt"] = now;
        switch (kind)
        {
            case PortalDeleteKind.Customer or PortalDeleteKind.Supplier:
                p["status"] = "Inactive";
                if (completely)
                {
                    foreach (var field in new[] { "phone", "address", "notes", "contactPerson", "tinProtected" }.Where(p.ContainsKey))
                    {
                        p[field] = null;
                    }

                    // The name stays: a counter that is offline now may still upload a debt of this person.
                    if (kind == PortalDeleteKind.Customer)
                    {
                        p["creditLimit"] = 0;
                    }
                }

                break;
            case PortalDeleteKind.Product:
                p["isActive"] = false;
                p["barcodes"] = new JsonArray();
                if (completely)
                {
                    p["sku"] = "DEL-" + record.Id.ToString("N")[^16..].ToUpperInvariant();
                    p["categoryId"] = null;
                    p["brandId"] = null;
                }

                break;
            default:
                p["isActive"] = false;
                break;
        }

        return p;
    }

    private static string? Text(JsonObject p, string field) => p[field] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string Word(PortalDeleteKind kind) => kind switch
    {
        PortalDeleteKind.Product => "product",
        PortalDeleteKind.Category => "category",
        PortalDeleteKind.Brand => "brand",
        PortalDeleteKind.Customer => "customer",
        PortalDeleteKind.Supplier => "supplier",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
