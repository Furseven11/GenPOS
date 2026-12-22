using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Portal;

public sealed record PortalUserRow(Guid Id, string Username, string DisplayName, bool IsActive, string Stores, string Roles);

public sealed record PortalRoleRow(Guid Id, string Code, string Name, bool IsSystem, bool IsOwner, int Permissions);

public sealed record PortalUserEdit(
    Guid Id,
    long RowVersion,
    string Username,
    string DisplayName,
    bool IsActive,
    IReadOnlyList<Guid> StoreIds,
    Guid? AllStoresRoleId,
    IReadOnlyDictionary<Guid, Guid> StoreRoles,
    IReadOnlyList<PortalStore> Stores,
    IReadOnlyList<PortalRoleRow> Roles);

/// <summary>What the owner chose. A store role applies at that store only; the all-stores role everywhere the user has access.</summary>
public sealed record PortalUserSave(Guid Id, long RowVersion, string DisplayName, bool IsActive, IReadOnlyList<Guid> StoreIds, Guid? AllStoresRoleId,
    IReadOnlyDictionary<Guid, Guid> StoreRoles, bool ResetPin);

public sealed record PortalPermission(string Key, string Description, bool Granted);

public sealed record PortalRoleEdit(Guid Id, long RowVersion, string Code, string Name, bool IsSystem, bool IsOwner, IReadOnlyList<PortalPermission> Permissions);

public sealed record PortalRoleSave(Guid Id, long RowVersion, IReadOnlyList<string> Permissions);

public sealed record PortalConflictRow(DateTimeOffset At, string Kind, string Record, string Device, long DeviceVersion, long ServerVersion);

/// <summary>
/// Portal side of central management for people (Sprint 10 Step 3b): the owner changes a user's name, store access, roles
/// and active state, resets a PIN, and changes role permissions. Each change is a new version in the server's master store
/// that every device downloads (server wins). PINs and passwords are never on the server: a PIN reset makes the PIN stop
/// working on every device until a manager sets a new one there.
/// </summary>
public sealed class PortalPeopleHandler(IPortalCatalogStore store, IPortalQueries queries, IPortalAuditLog audit, IClock clock)
{
    public const int ConflictsShown = 100;

    public async Task<IReadOnlyList<PortalUserRow>> UsersAsync(PortalActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var stores = (await queries.StoresAsync(actor.TenantId, cancellationToken)).ToDictionary(s => s.Id, s => s.Name);
        var roles = (await RolesCoreAsync(actor.TenantId, cancellationToken)).ToDictionary(r => r.Id, r => r.Name);
        return (await store.MasterAsync(actor.TenantId, "user", cancellationToken))
            .Select(u => JsonNode.Parse(u.PayloadJson)!.AsObject() is var p
                ? new PortalUserRow(u.Id, Str(p, "username") ?? "?", Str(p, "displayName") ?? "?", Str(p, "status") != "Disabled",
                    string.Join(", ", Ids(p, "branches").Select(b => stores.GetValueOrDefault(b, "another store"))),
                    string.Join(", ", Assignments(p).Select(a => roles.GetValueOrDefault(a.RoleId, "?")
                                                                + (a.StoreId is { } s ? $" ({stores.GetValueOrDefault(s, "store")})" : string.Empty)).Distinct()))
                : null!)
            .OrderBy(u => !u.IsActive).ThenBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<PortalRoleRow>> RolesAsync(PortalActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return await RolesCoreAsync(actor.TenantId, cancellationToken);
    }

    public async Task<PortalUserEdit> GetUserAsync(PortalActor actor, Guid userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var found = await store.MasterAsync(actor.TenantId, "user", userId, cancellationToken)
                    ?? throw new PortalNotFoundException("This user is not in your business.");
        var p = JsonNode.Parse(found.PayloadJson)!.AsObject();
        var assigned = Assignments(p).ToList();
        return new PortalUserEdit(found.Id, found.RowVersion, Str(p, "username") ?? "?", Str(p, "displayName") ?? "?", Str(p, "status") != "Disabled",
            Ids(p, "branches").ToList(), assigned.FirstOrDefault(a => a.StoreId is null)?.RoleId,
            assigned.Where(a => a.StoreId is not null).GroupBy(a => a.StoreId!.Value).ToDictionary(g => g.Key, g => g.First().RoleId),
            await queries.StoresAsync(actor.TenantId, cancellationToken), await RolesCoreAsync(actor.TenantId, cancellationToken));
    }

    public async Task SaveUserAsync(PortalActor actor, PortalUserSave input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var found = await store.MasterAsync(actor.TenantId, "user", input.Id, cancellationToken)
                    ?? throw new PortalNotFoundException("This user is not in your business.");
        if (found.RowVersion != input.RowVersion)
        {
            throw new PortalCatalogException("This user was changed on a device while you were editing. Open it again and redo your change.");
        }

        var name = (input.DisplayName ?? string.Empty).Trim();
        if (name.Length is 0 or > 100)
        {
            throw new PortalCatalogException("Type a name of up to 100 characters.");
        }

        var stores = (await queries.StoresAsync(actor.TenantId, cancellationToken)).Select(s => s.Id).ToHashSet();
        var storeIds = input.StoreIds.Distinct().ToList();
        if (storeIds.Count == 0 || storeIds.Any(s => !stores.Contains(s)))
        {
            throw new PortalCatalogException("Give the user at least one of your stores.");
        }

        var roles = await RolesCoreAsync(actor.TenantId, cancellationToken);
        var assignments = new List<(Guid RoleId, Guid? StoreId)>();
        if (input.AllStoresRoleId is { } all)
        {
            assignments.Add((all, null));
        }

        assignments.AddRange(input.StoreRoles.Where(kv => storeIds.Contains(kv.Key)).Select(kv => (kv.Value, (Guid?)kv.Key)));
        if (assignments.Count == 0)
        {
            throw new PortalCatalogException("Give the user a role for all stores or for each store.");
        }

        if (assignments.Any(a => roles.All(r => r.Id != a.RoleId)))
        {
            throw new PortalCatalogException("One of the roles is not in your business.");
        }

        // Never leave the business without an active owner.
        var ownerRole = roles.FirstOrDefault(r => r.IsOwner)?.Id;
        var p = JsonNode.Parse(found.PayloadJson)!.AsObject();
        var wasOwner = Str(p, "status") != "Disabled" && Assignments(p).Any(a => a.RoleId == ownerRole);
        var staysOwner = input.IsActive && assignments.Any(a => a.RoleId == ownerRole);
        if (wasOwner && !staysOwner)
        {
            var others = (await store.MasterAsync(actor.TenantId, "user", cancellationToken)).Where(u => u.Id != input.Id)
                .Select(u => JsonNode.Parse(u.PayloadJson)!.AsObject())
                .Any(o => Str(o, "status") != "Disabled" && Assignments(o).Any(a => a.RoleId == ownerRole));
            if (!others)
            {
                throw new PortalCatalogException("This is the only active owner. Make someone else an owner first.");
            }
        }

        var changes = new List<string>();
        if (name != Str(p, "displayName"))
        {
            changes.Add($"name {name}");
        }

        var status = input.IsActive ? "Active" : "Disabled";
        if (status != (Str(p, "status") ?? "Active"))
        {
            changes.Add(input.IsActive ? "enabled" : "disabled");
        }

        var before = Assignments(p).OrderBy(a => a.RoleId).ThenBy(a => a.StoreId).ToList();
        var after = assignments.Select(a => new Assigned(a.RoleId, a.StoreId)).Distinct().OrderBy(a => a.RoleId).ThenBy(a => a.StoreId).ToList();
        if (!before.SequenceEqual(after) || !Ids(p, "branches").Order().SequenceEqual(storeIds.Order()))
        {
            changes.Add("store access or roles");
        }

        if (input.ResetPin)
        {
            changes.Add("PIN reset");
        }

        if (changes.Count == 0)
        {
            return;
        }

        var now = clock.UtcNow;
        var version = found.RowVersion + 1;
        p["displayName"] = name;
        p["status"] = status;
        p["branches"] = new JsonArray(storeIds.Select(s => (JsonNode)JsonValue.Create(s)).ToArray());
        p["roles"] = new JsonArray(after.Select(a => (JsonNode)new JsonObject { ["roleId"] = a.RoleId, ["branchId"] = a.StoreId }).ToArray());
        p["rowVersion"] = version;
        p["updatedAt"] = now;
        if (input.ResetPin)
        {
            p["pinResetId"] = Guid.CreateVersion7();
        }

        if (!await store.SaveAsync(actor.TenantId, actor.UserId, [new PortalMasterWrite("user", input.Id, null, found.RowVersion, version, p.ToJsonString())],
                now, cancellationToken))
        {
            throw new PortalCatalogException("This user was changed on a device while you were editing. Open it again and redo your change.");
        }

        await audit.WriteAsync(actor.TenantId, actor.UserId, input.ResetPin ? "user.pin_reset" : "user.edited",
            $"{Str(p, "username")}: {string.Join("; ", changes)}", cancellationToken);
    }

    public async Task<PortalRoleEdit> GetRoleAsync(PortalActor actor, Guid roleId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var found = await store.MasterAsync(actor.TenantId, "role", roleId, cancellationToken)
                    ?? throw new PortalNotFoundException("This role is not in your business.");
        var p = JsonNode.Parse(found.PayloadJson)!.AsObject();
        var granted = Strs(p, "permissions").ToHashSet(StringComparer.Ordinal);
        var row = Row(found.Id, p);
        return new PortalRoleEdit(found.Id, found.RowVersion, row.Code, row.Name, row.IsSystem, row.IsOwner,
            Permissions.All.Select(d => new PortalPermission(d.Key, d.Description, row.IsOwner || granted.Contains(d.Key))).ToList());
    }

    public async Task SaveRoleAsync(PortalActor actor, PortalRoleSave input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var found = await store.MasterAsync(actor.TenantId, "role", input.Id, cancellationToken)
                    ?? throw new PortalNotFoundException("This role is not in your business.");
        var p = JsonNode.Parse(found.PayloadJson)!.AsObject();
        var row = Row(found.Id, p);
        if (row.IsOwner)
        {
            throw new PortalCatalogException("The Owner role always has every permission.");
        }

        if (found.RowVersion != input.RowVersion)
        {
            throw new PortalCatalogException("This role was changed on a device while you were editing. Open it again and redo your change.");
        }

        var keys = input.Permissions.Distinct(StringComparer.Ordinal).ToList();
        if (keys.FirstOrDefault(k => !Permissions.IsKnown(k)) is { } unknown)
        {
            throw new PortalCatalogException($"Unknown permission {unknown}.");
        }

        // Permissions newer than this server version are kept as they are.
        var kept = Strs(p, "permissions").Where(k => !Permissions.IsKnown(k));
        var before = Strs(p, "permissions").Where(Permissions.IsKnown).ToHashSet(StringComparer.Ordinal);
        var added = keys.Where(k => !before.Contains(k)).ToList();
        var removed = before.Where(k => !keys.Contains(k)).ToList();
        if (added.Count == 0 && removed.Count == 0)
        {
            return;
        }

        var now = clock.UtcNow;
        var version = found.RowVersion + 1;
        p["permissions"] = new JsonArray(keys.Concat(kept).Order(StringComparer.Ordinal).Select(k => (JsonNode)JsonValue.Create(k)!).ToArray());
        p["rowVersion"] = version;
        p["updatedAt"] = now;
        if (!await store.SaveAsync(actor.TenantId, actor.UserId, [new PortalMasterWrite("role", input.Id, null, found.RowVersion, version, p.ToJsonString())],
                now, cancellationToken))
        {
            throw new PortalCatalogException("This role was changed on a device while you were editing. Open it again and redo your change.");
        }

        await audit.WriteAsync(actor.TenantId, actor.UserId, "role.edited",
            $"{row.Name}: added {(added.Count == 0 ? "none" : string.Join(", ", added))}; removed {(removed.Count == 0 ? "none" : string.Join(", ", removed))}",
            cancellationToken);
    }

    public async Task<IReadOnlyList<PortalConflictRow>> ConflictsAsync(PortalActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return (await store.ConflictsAsync(actor.TenantId, ConflictsShown, cancellationToken))
            .Select(c => new PortalConflictRow(c.At, KindName(c.Kind), c.RecordName ?? "(removed)", c.DeviceName ?? "a device", c.DeviceVersion, c.ServerVersion))
            .ToList();
    }

    private static string KindName(string kind) => kind switch
    {
        "product" => "Product",
        "price_list" => "Price list",
        "unit" => "Unit",
        "category" => "Category",
        "brand" => "Brand",
        "customer" => "Customer",
        "supplier" => "Supplier",
        "branch" => "Store",
        "role" => "Role",
        "user" => "User",
        _ => kind,
    };

    private async Task<IReadOnlyList<PortalRoleRow>> RolesCoreAsync(Guid tenantId, CancellationToken ct) =>
        (await store.MasterAsync(tenantId, "role", ct)).Select(r => Row(r.Id, JsonNode.Parse(r.PayloadJson)!.AsObject()))
        .OrderBy(r => !r.IsSystem).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static PortalRoleRow Row(Guid id, JsonObject p)
    {
        var system = p["isSystem"]?.GetValueKind() == JsonValueKind.True;
        var code = Str(p, "code") ?? "?";
        return new PortalRoleRow(id, code, Str(p, "name") ?? code, system, system && code == SystemRoles.Owner, Strs(p, "permissions").Count());
    }

    private sealed record Assigned(Guid RoleId, Guid? StoreId);

    private static IEnumerable<Assigned> Assignments(JsonObject p) =>
        p["roles"] is JsonArray a
            ? a.OfType<JsonObject>().Select(x => Guid.TryParse(Str(x, "roleId"), out var r) ? new Assigned(r, Guid.TryParse(Str(x, "branchId"), out var b) ? b : null) : null)
                .OfType<Assigned>()
            : [];

    private static IEnumerable<Guid> Ids(JsonObject p, string name) =>
        Strs(p, name).Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty);

    private static IEnumerable<string> Strs(JsonObject p, string name) =>
        p[name] is JsonArray a ? a.Where(x => x?.GetValueKind() == JsonValueKind.String).Select(x => x!.GetValue<string>()) : [];

    private static string? Str(JsonObject p, string name) =>
        p[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
}
