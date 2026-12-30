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

    /// <summary>The services a category was made in (docs/SPRINT-39.md), so that it shows there before it has products.</summary>
    public BusinessArea Areas { get; init; }
}

/// <summary>The categories and brands that a form offers; null = all of them.</summary>
public sealed record PortalGroupOffer(IReadOnlySet<Guid>? Categories, IReadOnlySet<Guid>? Brands)
{
    public static readonly PortalGroupOffer All = new(null, null);

    /// <param name="chosen">What the product has already stays on the list.</param>
    public IReadOnlyList<PortalNamed> Of(PortalGroupKind kind, IReadOnlyList<PortalNamed> all, Guid? chosen = null)
    {
        ArgumentNullException.ThrowIfNull(all);
        return (kind == PortalGroupKind.Brand ? Brands : Categories) is { } here ? all.Where(n => here.Contains(n.Id) || n.Id == chosen).ToList() : all;
    }
}

/// <param name="WithoutCategory">How many products have no category yet; 0 on the list of brands.</param>
public sealed record PortalGroupsView(IReadOnlyList<PortalGroupRow> Rows, int Total, int Page, int PageSize, string? Search, bool UsedOnly, int WithoutCategory = 0);

/// <param name="Children">The sub-categories right under it.</param>
/// <param name="Parents">Categories it can be put under; empty for a brand, or while it has sub-categories.</param>
public sealed record PortalGroupEdit(PortalGroupRow Group, IReadOnlyList<PortalGroupRow> Children, IReadOnlyList<PortalNamed> Parents)
{
    public bool HasChildren => Children.Count > 0;

    /// <summary>Categories have a limited depth (<see cref="Category.MaxDepth"/>).</summary>
    public bool CanHaveChildren => Group.Depth < Category.MaxDepth;
}

/// <summary>What else the category form saves in the same step (docs/SPRINT-33.md).</summary>
/// <param name="NewChildren">New sub-categories; the ids come with the form, so a form sent twice adds them once.</param>
/// <param name="Products">Products without a category, by the category they go to: this one, or a sub-category of it, old or new.</param>
public sealed record PortalGroupMore(IReadOnlyList<PortalNamed> NewChildren, IReadOnlyDictionary<Guid, IReadOnlyCollection<Guid>> Products)
{
    public static readonly PortalGroupMore Nothing = new([], new Dictionary<Guid, IReadOnlyCollection<Guid>>());
}

/// <summary>Products to choose from: the first ones by name, and how many there are.</summary>
public sealed record PortalGroupPick(IReadOnlyList<PortalProductRow> Rows, int Total);

/// <summary>
/// Categories and brands on the portal (docs/SPRINT-28.md), with the devices' own rules by the same domain classes. Every device downloads the change.
/// A category's warranty is set on a device and stays as it is.
/// </summary>
public sealed class PortalGroupsHandler(IPortalCatalogStore store, IPortalAuditLog audit, IClock clock, IAccountStore accounts, PortalItemFilters filters)
{
    public const int PageSize = 50;

    /// <summary>The form shows this many products to choose from. With more, its search box asks the server.</summary>
    public const int PickSize = 200;

    /// <summary>In one save, so that a page can't be sent with an endless list.</summary>
    public const int MostChildren = 20;
    public const int MostProducts = 1000;

    /// <param name="usedOnly">Leaves out the ones without products; every business starts with a long list of usual names.</param>
    /// <param name="service">Only those of one service: made there, or with products it uses. Null = all.</param>
    public async Task<PortalGroupsView> ListAsync(PortalActor actor, PortalGroupKind kind, string? search, bool usedOnly, int page, BusinessArea? service = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var text = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var show = (await filters.PlacesAsync(actor, ct)).Checked(service);
        var all = show is { } one ? await HereAsync(actor, kind, one, usedOnly, ct) : await RowsAsync(store, actor.TenantId, kind, ct);
        var rows = all.Where(g => (!usedOnly || show is not null || g.Products > 0 || all.Any(c => c.Products > 0 && IsUnder(all, c, g.Id)))
            && (text is null || g.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))).ToList();
        page = Math.Clamp(page, 1, Math.Max(1, (rows.Count + PageSize - 1) / PageSize));
        var without = kind == PortalGroupKind.Category ? (await PickAsync(actor, null, 1, service, ct)).Total : 0;
        return new PortalGroupsView(rows.Skip((page - 1) * PageSize).Take(PageSize).ToList(), rows.Count, page, PageSize, text, usedOnly, without);
    }

    /// <summary>What the forms of one service offer: its own categories and brands, and names nobody uses yet. Without a service, all of them.</summary>
    public async Task<PortalGroupOffer> OfferAsync(PortalActor actor, BusinessArea? service, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var places = await filters.PlacesAsync(actor, ct);
        if (ServiceRules.IsOne(places.Active) || places.Checked(service) is not { } show)
        {
            return PortalGroupOffer.All;
        }

        async Task<IReadOnlySet<Guid>> Of(PortalGroupKind kind) => (await HereAsync(actor, kind, show, false, ct)).Select(g => g.Id).ToHashSet();
        return new PortalGroupOffer(await Of(PortalGroupKind.Category), await Of(PortalGroupKind.Brand));
    }

    private async Task<IReadOnlyList<PortalGroupRow>> HereAsync(PortalActor actor, PortalGroupKind kind, BusinessArea service, bool usedOnly, CancellationToken ct)
    {
        // Names nobody uses yet belong to no service; they show with "all" ticked, so they can be used here. The usual names that every business
        // starts with are a store's goods, so the other services leave them out.
        IReadOnlySet<string> usual = service == BusinessArea.Store ? new HashSet<string>() : BuiltInCatalog.NamesOf(kind == PortalGroupKind.Brand);
        var unused = usedOnly ? [] : (await RowsAsync(store, actor.TenantId, kind, ct))
            .Where(g => g.Products == 0 && g.Areas == BusinessArea.None && !usual.Contains(g.Name)).Select(g => g.Id).ToHashSet();
        var here = (await RowsAsync(store, actor.TenantId, kind, ct, (await ListedAsync(actor, service, ct)).Contains)).ToList();
        bool Mine(PortalGroupRow g) => g.Products > 0 || (g.Areas & service) != 0;
        return here.Where(g => Mine(g) || here.Any(c => Mine(c) && IsUnder(here, c, g.Id)) || unused.Contains(g.Id)).ToList();
    }

    /// <summary>The products that have no category yet.</summary>
    public async Task<PortalGroupPick> PickAsync(PortalActor actor, string? search, int take = PickSize, BusinessArea? service = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var text = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var only = (await filters.PlacesAsync(actor, ct)).Checked(service) is { } show ? await ListedAsync(actor, show, ct) : null;
        var (rows, total) = await store.ProductsAsync(actor.TenantId, new PortalItemQuery(text, null, true, only), 0, take, ct);
        return new PortalGroupPick(rows, total);
    }

    private async Task<HashSet<Guid>> ListedAsync(PortalActor actor, BusinessArea service, CancellationToken ct)
    {
        var places = await filters.PlacesAsync(actor, ct);
        var lists = new AreaFilter(service, places.Active);
        return places.Products.Where(p => lists.Includes(p.Value)).Select(p => p.Key).ToHashSet();
    }

    /// <param name="service">Counts and offers only what belongs to this service.</param>
    public async Task<PortalGroupEdit> GetAsync(PortalActor actor, PortalGroupKind kind, Guid id, BusinessArea? service = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var all = await RowsAsync(store, actor.TenantId, kind, ct);
        var group = all.FirstOrDefault(g => g.Id == id) ?? throw NotFound(kind);
        var children = all.Where(g => g.ParentId == id).ToList();
        var places = await filters.PlacesAsync(actor, ct);
        if (ServiceRules.IsOne(places.Active) || places.Checked(service) is not { } show)
        {
            return new PortalGroupEdit(group, children, children.Count > 0 ? [] : Parents(all, kind, id));
        }

        var counts = (await RowsAsync(store, actor.TenantId, kind, ct, (await ListedAsync(actor, show, ct)).Contains)).ToDictionary(g => g.Id, g => g.Products);
        var here = (await HereAsync(actor, kind, show, false, ct)).Select(g => g.Id).ToHashSet();
        return new PortalGroupEdit(group with { Products = counts.GetValueOrDefault(id) },
            children.Where(c => here.Contains(c.Id)).Select(c => c with { Products = counts.GetValueOrDefault(c.Id) }).ToList(),
            children.Count > 0 ? [] : Parents(all.Where(g => here.Contains(g.Id) || g.Id == group.ParentId).ToList(), kind, id));
    }

    private static List<PortalNamed> Parents(IReadOnlyList<PortalGroupRow> all, PortalGroupKind kind, Guid? self) => kind == PortalGroupKind.Brand
        ? []
        : all.Where(g => g.Id != self && g.Depth < Domain.Catalog.Category.MaxDepth).Select(g => new PortalNamed(g.Id, g.FullName)).ToList();

    /// <param name="id">Made with the page, so a form sent twice adds one record.</param>
    public async Task AddAsync(PortalActor actor, PortalGroupKind kind, Guid id, string? name, Guid? parentId, PortalGroupMore? more = null,
        BusinessArea? service = null, CancellationToken ct = default)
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

        service = (await filters.PlacesAsync(actor, ct)).Checked(service);
        var (made, payload) = Make(actor.TenantId, kind, id, name, Parent(actor.TenantId, all, kind, parentId), service);
        EnsureNameFree(all, kind, id, made, parentId);
        var writes = new List<PortalMasterWrite> { new(Word(kind), id, null, 0, 1, payload.ToJsonString()) };
        var notes = new List<(string Action, string Text)> { (Word(kind) + ".added", made) };
        var above = all.FirstOrDefault(g => g.Id == parentId);
        await AddMoreAsync(actor, kind, new PortalGroupRow(id, 1, made, parentId, above is null ? [] : [.. above.Path, above.Name], 0, true) { Areas = service ?? BusinessArea.None }, all, more, writes, notes, ct);
        await SaveAsync(actor, writes, notes, "It could not be saved, because something changed meanwhile. Open it again and redo it.", ct);
    }

    public async Task SaveAsync(PortalActor actor, PortalGroupKind kind, Guid id, long rowVersion, string? name, Guid? parentId, bool isActive, PortalGroupMore? more = null,
        CancellationToken ct = default)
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
        var writes = new List<PortalMasterWrite>();
        var notes = new List<(string Action, string Text)>();
        if (made != old.Name || parentId != old.ParentId || isActive != old.IsActive)
        {
            EnsureNameFree(all, kind, id, made, parentId);
            writes.Add(Changed(record, kind, payload, made, parentId, isActive));
            notes.Add((Word(kind) + ".edited", made == old.Name ? made : $"'{old.Name}' to '{made}'"));
        }

        var above = all.FirstOrDefault(g => g.Id == parentId);
        await AddMoreAsync(actor, kind, old with { Name = made, ParentId = parentId, Path = above is null ? [] : [.. above.Path, above.Name] }, all, more, writes, notes, ct);
        if (writes.Count > 0)
        {
            await SaveAsync(actor, writes, notes, changedMeanwhile, ct);
        }
    }

    private PortalMasterWrite Changed(PortalMasterRecord record, PortalGroupKind kind, JsonObject payload, string made, Guid? parentId, bool isActive)
    {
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
        return new PortalMasterWrite(Word(kind), record.Id, null, record.RowVersion, record.RowVersion + 1, p.ToJsonString());
    }

    /// <summary>Adds the new sub-categories and the chosen products to what is saved with this category.</summary>
    private async Task AddMoreAsync(PortalActor actor, PortalGroupKind kind, PortalGroupRow group, IReadOnlyList<PortalGroupRow> all, PortalGroupMore? more,
        List<PortalMasterWrite> writes, List<(string Action, string Text)> notes, CancellationToken ct)
    {
        if (more is null || kind != PortalGroupKind.Category)
        {
            return;
        }

        var names = more.NewChildren.Where(c => !string.IsNullOrWhiteSpace(c.Name)).ToList();
        if (names.Count > MostChildren || more.Products.Sum(p => p.Value.Count) > MostProducts)
        {
            throw new PortalCatalogException($"That is too much for one save. Add up to {MostChildren} sub-categories and {MostProducts:#,0} products at a time.");
        }

        var known = all.Where(g => g.Id != group.Id).Append(group).ToList();
        foreach (var child in names)
        {
            if (known.FirstOrDefault(g => g.Id == child.Id) is { } there)
            {
                if (child.Id == Guid.Empty || there.ParentId != group.Id)
                {
                    throw new PortalCatalogException("Open the page again and redo it.");
                }

                continue; // the form was sent twice
            }

            if (child.Id == Guid.Empty)
            {
                throw new PortalCatalogException("Open the page again and redo it.");
            }

            var (made, payload) = Make(actor.TenantId, kind, child.Id, child.Name, Parent(actor.TenantId, known, kind, group.Id), group.Areas);
            EnsureNameFree(known, kind, child.Id, made, group.Id);
            known.Add(new PortalGroupRow(child.Id, 1, made, group.Id, [.. group.Path, group.Name], 0, true));
            writes.Add(new PortalMasterWrite(Word(kind), child.Id, null, 0, 1, payload.ToJsonString()));
            notes.Add((Word(kind) + ".added", $"{group.Name} › {made}"));
        }

        if (more.Products.All(p => p.Value.Count == 0))
        {
            return;
        }

        var products = (await store.MasterAsync(actor.TenantId, "product", ct)).ToDictionary(p => p.Id);
        var placed = new HashSet<Guid>();
        foreach (var (target, chosen) in more.Products.Where(p => p.Value.Count > 0))
        {
            var into = known.FirstOrDefault(g => g.Id == target && (g.Id == group.Id || g.ParentId == group.Id))
                       ?? throw new PortalCatalogException("Choose the products again: their sub-category is not there any more.");
            var moved = 0;
            foreach (var id in chosen)
            {
                if (!placed.Add(id) || !products.TryGetValue(id, out var record))
                {
                    throw new PortalCatalogException("A product you chose was deleted or chosen twice. Choose the products again.");
                }

                var p = JsonNode.Parse(record.PayloadJson)!.AsObject();
                if (Id(record.PayloadJson, "categoryId") is { } has)
                {
                    if (has == target)
                    {
                        continue; // the form was sent twice
                    }

                    throw new PortalCatalogException($"{p["name"]?.GetValue<string>()} got another category meanwhile. Choose the products again.");
                }

                p["categoryId"] = target.ToString();
                p["rowVersion"] = record.RowVersion + 1;
                p["updatedAt"] = clock.UtcNow;
                writes.Add(new PortalMasterWrite("product", id, null, record.RowVersion, record.RowVersion + 1, p.ToJsonString()));
                moved++;
            }

            if (moved > 0)
            {
                notes.Add(("category.products", $"{moved} put in {into.FullName}"));
            }
        }
    }

    private async Task SaveAsync(PortalActor actor, IReadOnlyList<PortalMasterWrite> writes, List<(string Action, string Text)> notes, string refused, CancellationToken ct)
    {
        if (!await store.SaveAsync(actor.TenantId, actor.UserId, writes, clock.UtcNow, ct))
        {
            throw new PortalCatalogException(refused);
        }

        foreach (var (action, text) in notes)
        {
            await audit.WriteAsync(actor.TenantId, actor.UserId, action, text, ct);
        }
    }

    /// <summary>All of them, each category followed by what is under it.</summary>
    internal static async Task<IReadOnlyList<PortalGroupRow>> RowsAsync(IPortalCatalogStore store, Guid tenantId, PortalGroupKind kind, CancellationToken ct,
        Func<Guid, bool>? counted = null)
    {
        var counts = (await store.MasterAsync(tenantId, "product", ct)).Where(p => counted is null || counted(p.Id)).Select(p => Id(p.PayloadJson, Field(kind))).Where(id => id is not null)
            .GroupBy(id => id!.Value).ToDictionary(g => g.Key, g => g.Count());
        var records = (await store.MasterAsync(tenantId, Word(kind), ct)).Select(r =>
        {
            using var doc = JsonDocument.Parse(r.PayloadJson);
            var p = doc.RootElement;
            return (r.Id, r.RowVersion, Name: p.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?",
                Parent: kind == PortalGroupKind.Category ? Id(p, "parentId") : null, Active: !p.TryGetProperty("isActive", out var a) || a.ValueKind != JsonValueKind.False,
                Areas: p.TryGetProperty("areas", out var s) && Enum.TryParse<BusinessArea>(s.GetString(), out var areas) ? areas & BusinessArea.All : BusinessArea.None);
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
                rows.Add(new PortalGroupRow(r.Id, r.RowVersion, r.Name, r.Parent, path, counts.GetValueOrDefault(r.Id), r.Active) { Areas = r.Areas });
                Add(r.Id, [.. path, r.Name]);
            }
        }
    }

    /// <summary>The categories to choose from on a product, each with those above it, so a list can open and close them (docs/SPRINT-46.md).</summary>
    internal static async Task<IReadOnlyList<PortalNamed>> CategoriesAsync(IPortalCatalogStore store, Guid tenantId, CancellationToken ct)
    {
        var parents = (await store.MasterAsync(tenantId, "category", ct)).ToDictionary(r => r.Id, r =>
        {
            using var doc = JsonDocument.Parse(r.PayloadJson);
            return Id(doc.RootElement, "parentId");
        });
        var list = await store.CategoriesAsync(tenantId, ct);
        var names = list.ToDictionary(c => c.Id, c => c.Name);
        string PathOf(Guid id, int depth) => depth < Domain.Catalog.Category.MaxDepth && parents.GetValueOrDefault(id) is { } above && names.ContainsKey(above)
            ? PathOf(above, depth + 1) + ChoiceTree.Separator + names[id] : names[id];
        return list.Select(c => c with { Path = PathOf(c.Id, 1) }).OrderBy(c => c.Path, StringComparer.CurrentCultureIgnoreCase).ToList();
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
        List<PortalMasterWrite> writes, BusinessArea? service = null)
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
        writes.Add(new PortalMasterWrite(Word(kind), made, null, 0, 1, Make(tenantId, kind, made, name, null, service).Payload.ToJsonString()));
        return made;
    }

    private static (string Name, JsonObject Payload) Make(Guid tenantId, PortalGroupKind kind, Guid id, string? name, Category? parent,
        BusinessArea? service = null) => PortalNewProductHandler.Rule(() =>
    {
        var now = DateTimeOffset.UtcNow;
        if (kind == PortalGroupKind.Brand)
        {
            var brand = new Brand(id, tenantId, name!, now);
            return (brand.Name, Node(CatalogPayloads.Brand(brand)));
        }

        var category = new Category(id, tenantId, name!, parent, now);
        if (service is { } made)
        {
            category.SetAreas(made, now);
        }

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
