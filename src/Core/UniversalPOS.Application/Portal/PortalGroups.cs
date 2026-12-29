using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Portal;

/// <summary>The two ways products are grouped.</summary>
public enum PortalGroupKind
{
    Category = 1,
    Brand = 2,
}

/// <param name="Path">Names of the categories above it, topmost first; empty for a brand.</param>
/// <param name="Products">How many products are in it, without those of its sub-categories.</param>
public sealed record PortalGroupRow(Guid Id, long RowVersion, string Name, Guid? ParentId, IReadOnlyList<string> Path, int Products, bool IsActive)
{
    public int Depth => Path.Count + 1;

    public string FullName => string.Join(" › ", [.. Path, Name]);
}

public sealed record PortalGroupsView(IReadOnlyList<PortalGroupRow> Rows, int Total, int Page, int PageSize, string? Search, bool UsedOnly);

/// <param name="Parents">Categories it can be put under; empty for a brand, or while it has sub-categories.</param>
public sealed record PortalGroupEdit(PortalGroupRow Group, bool HasChildren, IReadOnlyList<PortalNamed> Parents);

/// <summary>
/// Categories and brands on the portal (docs/SPRINT-28.md), with the devices' own rules by the same domain classes. Every device downloads the change.
/// A category's warranty is set on a device and stays as it is.
/// </summary>
public sealed class PortalGroupsHandler(IPortalCatalogStore store, IPortalAuditLog audit, IClock clock, IAccountStore accounts)
{
    public const int PageSize = 50;

    /// <param name="usedOnly">Leaves out the ones without products; every business starts with a long list of usual names.</param>
    public async Task<PortalGroupsView> ListAsync(PortalActor actor, PortalGroupKind kind, string? search, bool usedOnly, int page, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var text = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var all = await RowsAsync(store, actor.TenantId, kind, ct);
        var rows = all.Where(g => (!usedOnly || g.Products > 0 || all.Any(c => c.Products > 0 && IsUnder(all, c, g.Id)))
            && (text is null || g.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))).ToList();
        page = Math.Clamp(page, 1, Math.Max(1, (rows.Count + PageSize - 1) / PageSize));
        return new PortalGroupsView(rows.Skip((page - 1) * PageSize).Take(PageSize).ToList(), rows.Count, page, PageSize, text, usedOnly);
    }

    public async Task<PortalGroupEdit> GetAsync(PortalActor actor, PortalGroupKind kind, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var all = await RowsAsync(store, actor.TenantId, kind, ct);
        var group = all.FirstOrDefault(g => g.Id == id) ?? throw NotFound(kind);
        var hasChildren = all.Any(g => g.ParentId == id);
        return new PortalGroupEdit(group, hasChildren, hasChildren ? [] : Parents(all, kind, id));
    }

    /// <summary>What a new category can be put under.</summary>
    public async Task<IReadOnlyList<PortalNamed>> ParentsAsync(PortalActor actor, PortalGroupKind kind, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return kind == PortalGroupKind.Brand ? [] : Parents(await RowsAsync(store, actor.TenantId, kind, ct), kind, null);
    }

    private static List<PortalNamed> Parents(IReadOnlyList<PortalGroupRow> all, PortalGroupKind kind, Guid? self) => kind == PortalGroupKind.Brand
        ? []
        : all.Where(g => g.Id != self && g.Depth < Domain.Catalog.Category.MaxDepth).Select(g => new PortalNamed(g.Id, g.FullName)).ToList();

    /// <param name="id">Made with the page, so a form sent twice adds one record.</param>
    public async Task AddAsync(PortalActor actor, PortalGroupKind kind, Guid id, string? name, Guid? parentId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        if (id == Guid.Empty)
        {
            throw new PortalCatalogException("Open the page again and redo it.");
        }

        var all = await RowsAsync(store, actor.TenantId, kind, ct);
        if (all.Any(g => g.Id == id))
        {
            return;
        }

        var (made, payload) = Make(actor.TenantId, kind, id, name, Parent(actor.TenantId, all, kind, parentId));
        EnsureNameFree(all, kind, id, made, parentId);
        await SaveAsync(actor, new PortalMasterWrite(Word(kind), id, null, 0, 1, payload.ToJsonString()), "It could not be added. Try again.", ct);
        await audit.WriteAsync(actor.TenantId, actor.UserId, Word(kind) + ".added", made, ct);
    }

    public async Task SaveAsync(PortalActor actor, PortalGroupKind kind, Guid id, long rowVersion, string? name, Guid? parentId, bool isActive, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var all = await RowsAsync(store, actor.TenantId, kind, ct);
        var old = all.FirstOrDefault(g => g.Id == id) ?? throw NotFound(kind);
        var record = await store.MasterAsync(actor.TenantId, Word(kind), id, ct) ?? throw NotFound(kind);
        var changedMeanwhile = $"This {Word(kind)} was changed on a counter while you were editing. Open it again and redo your change.";
        if (record.RowVersion != rowVersion)
        {
            throw new PortalCatalogException(changedMeanwhile);
        }

        if (kind == PortalGroupKind.Brand || parentId == old.ParentId)
        {
            parentId = old.ParentId;
        }
        else if (all.Any(g => g.ParentId == id))
        {
            throw new PortalCatalogException("Move or delete its sub-categories first.");
        }

        var (made, payload) = Make(actor.TenantId, kind, id, name, Parent(actor.TenantId, all, kind, parentId));
        if (made == old.Name && parentId == old.ParentId && isActive == old.IsActive)
        {
            return;
        }

        EnsureNameFree(all, kind, id, made, parentId);
        var p = JsonNode.Parse(record.PayloadJson)!.AsObject();
        p["name"] = made;
        p["isActive"] = isActive;
        if (kind == PortalGroupKind.Category)
        {
            p["parentId"] = parentId?.ToString();
            p["depth"] = payload["depth"]?.DeepClone();
        }

        p["rowVersion"] = record.RowVersion + 1;
        p["updatedAt"] = clock.UtcNow;
        await SaveAsync(actor, new PortalMasterWrite(Word(kind), id, null, record.RowVersion, record.RowVersion + 1, p.ToJsonString()), changedMeanwhile, ct);
        await audit.WriteAsync(actor.TenantId, actor.UserId, Word(kind) + ".edited", made == old.Name ? made : $"'{old.Name}' to '{made}'", ct);
    }

    private async Task SaveAsync(PortalActor actor, PortalMasterWrite write, string refused, CancellationToken ct)
    {
        if (!await store.SaveAsync(actor.TenantId, actor.UserId, [write], clock.UtcNow, ct))
        {
            throw new PortalCatalogException(refused);
        }
    }

    /// <summary>All of them, each category followed by what is under it.</summary>
    internal static async Task<IReadOnlyList<PortalGroupRow>> RowsAsync(IPortalCatalogStore store, Guid tenantId, PortalGroupKind kind, CancellationToken ct)
    {
        var counts = (await store.MasterAsync(tenantId, "product", ct)).Select(p => Id(p.PayloadJson, Field(kind))).Where(id => id is not null)
            .GroupBy(id => id!.Value).ToDictionary(g => g.Key, g => g.Count());
        var records = (await store.MasterAsync(tenantId, Word(kind), ct)).Select(r =>
        {
            using var doc = JsonDocument.Parse(r.PayloadJson);
            var p = doc.RootElement;
            return (r.Id, r.RowVersion, Name: p.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?",
                Parent: kind == PortalGroupKind.Category ? Id(p, "parentId") : null, Active: !p.TryGetProperty("isActive", out var a) || a.ValueKind != JsonValueKind.False);
        }).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var known = records.Select(r => r.Id).ToHashSet();
        var under = records.ToLookup(r => r.Parent is { } parent && known.Contains(parent) && parent != r.Id ? parent : Guid.Empty);
        var rows = new List<PortalGroupRow>();
        Add(Guid.Empty, []);
        return rows;

        void Add(Guid parent, IReadOnlyList<string> path)
        {
            if (path.Count > Domain.Catalog.Category.MaxDepth)
            {
                return;
            }

            foreach (var r in under[parent])
            {
                rows.Add(new PortalGroupRow(r.Id, r.RowVersion, r.Name, r.Parent, path, counts.GetValueOrDefault(r.Id), r.Active));
                Add(r.Id, [.. path, r.Name]);
            }
        }
    }

    /// <summary>The brands to choose from on a product.</summary>
    internal static async Task<IReadOnlyList<PortalNamed>> BrandsAsync(IPortalCatalogStore store, Guid tenantId, CancellationToken ct) =>
        (await store.MasterAsync(tenantId, "brand", ct)).Select(r =>
        {
            using var doc = JsonDocument.Parse(r.PayloadJson);
            return new PortalNamed(r.Id, doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?");
        }).OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>A chosen group, or a typed name: the one that has it already, else a new one that is written with the product.</summary>
    internal static Guid? ChosenOrNew(Guid tenantId, PortalGroupKind kind, Guid? chosen, string? typed, IReadOnlyList<PortalNamed> known, DateTimeOffset now,
        List<PortalMasterWrite> writes)
    {
        if (typed?.Trim() is not { Length: > 0 } name)
        {
            return chosen is { } id && known.All(k => k.Id != id) ? throw new PortalCatalogException($"Choose one of your {Words(kind)}.") : chosen;
        }

        if (known.FirstOrDefault(k => string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase)) is { } same)
        {
            return same.Id;
        }

        var made = Guid.CreateVersion7(now);
        writes.Add(new PortalMasterWrite(Word(kind), made, null, 0, 1, Make(tenantId, kind, made, name, null).Payload.ToJsonString()));
        return made;
    }

    private static (string Name, JsonObject Payload) Make(Guid tenantId, PortalGroupKind kind, Guid id, string? name, Category? parent) => PortalNewProductHandler.Rule(() =>
    {
        var now = DateTimeOffset.UtcNow;
        if (kind == PortalGroupKind.Brand)
        {
            var brand = new Brand(id, tenantId, name!, now);
            return (brand.Name, Node(CatalogPayloads.Brand(brand)));
        }

        var category = new Category(id, tenantId, name!, parent, now);
        return (category.Name, Node(CatalogPayloads.Category(category)));
    });

    private static JsonObject Node(object payload) => JsonSerializer.SerializeToNode(payload, JsonSerializerOptions.Web)!.AsObject();

    /// <summary>The chosen parent as the domain knows it, so that its own rule about the depth applies.</summary>
    private static Category? Parent(Guid tenantId, IReadOnlyList<PortalGroupRow> all, PortalGroupKind kind, Guid? id)
    {
        if (id is not { } wanted || kind == PortalGroupKind.Brand)
        {
            return null;
        }

        var row = all.FirstOrDefault(g => g.Id == wanted) ?? throw new PortalCatalogException("Choose one of your categories.");
        return PortalNewProductHandler.Rule(() => new Category(row.Id, tenantId, row.Name, row.ParentId is { } above ? Parent(tenantId, all, kind, above) : null,
            DateTimeOffset.UnixEpoch));
    }

    private static void EnsureNameFree(IReadOnlyList<PortalGroupRow> all, PortalGroupKind kind, Guid self, string name, Guid? parentId)
    {
        if (all.Any(g => g.Id != self && g.ParentId == parentId && string.Equals(g.Name, name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new PortalCatalogException($"There is already a {Word(kind)} called {name}{(parentId is null ? string.Empty : " there")}.");
        }
    }

    private static bool IsUnder(IReadOnlyList<PortalGroupRow> all, PortalGroupRow row, Guid parent)
    {
        for (var above = row.ParentId; above is { } id; above = all.FirstOrDefault(g => g.Id == id)?.ParentId)
        {
            if (id == parent)
            {
                return true;
            }
        }

        return false;
    }

    private static Guid? Id(string payload, string field)
    {
        using var doc = JsonDocument.Parse(payload);
        return Id(doc.RootElement, field);
    }

    private static Guid? Id(JsonElement p, string field) =>
        p.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String && Guid.TryParse(v.GetString(), out var id) && id != Guid.Empty ? id : null;

    private static PortalNotFoundException NotFound(PortalGroupKind kind) => new($"This {Word(kind)} is not in your business.");

    /// <summary>The kind of its records.</summary>
    internal static string Word(PortalGroupKind kind) => kind == PortalGroupKind.Category ? "category" : "brand";

    private static string Words(PortalGroupKind kind) => kind == PortalGroupKind.Category ? "categories" : "brands";

    /// <summary>The field of a product that names it.</summary>
    internal static string Field(PortalGroupKind kind) => kind == PortalGroupKind.Category ? "categoryId" : "brandId";
}
