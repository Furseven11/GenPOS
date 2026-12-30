using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Portal;

public sealed record PortalBranchEdit(Guid Id, long RowVersion, string Code, string Name, string? Address);

/// <summary>
/// Branches on the portal (docs/SPRINT-23.md): the owner adds one and changes its name and address, like in the app. The plan's number of branches is
/// checked as for one added on a counter. Every counter downloads the change.
/// </summary>
public sealed class PortalBranchHandler(IPortalCatalogStore store, IPortalQueries queries, IPortalAuditLog audit, IClock clock, IAccountStore accounts)
{
    /// <summary>The kinds of selling the business has, to choose from for a new branch.</summary>
    public async Task<IReadOnlyList<string>> ServicesAsync(PortalActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return Services(await accounts.ForTenantAsync(actor.TenantId, cancellationToken));
    }

    private List<string> Services(AccountInfo? account)
    {
        var now = clock.UtcNow;
        return PlanFeatures.SellingModules.Where(m => account?.Bought(m, now) ?? true).ToList();
    }

    /// <param name="id">Made with the page, so a form sent twice adds one branch.</param>
    /// <param name="services">What the branch sells (docs/SPRINT-43.md). Not asked when the business has one kind of selling.</param>
    public async Task AddAsync(PortalActor actor, Guid id, string? code, string? name, string? address, IReadOnlySet<string> services,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(actor);
        var all = await queries.StoresAsync(actor.TenantId, cancellationToken);
        if (all.Any(b => b.Id == id))
        {
            return;
        }

        if (id == Guid.Empty || all.Count == 0)
        {
            throw new PortalCatalogException(id == Guid.Empty ? "Open the page again and redo it." : "Link your first counter before adding a branch here. It brings your business to the portal.");
        }

        var now = clock.UtcNow;
        var branch = Rule(() => new Branch(id, actor.TenantId, code ?? string.Empty, name ?? string.Empty, string.IsNullOrWhiteSpace(address) ? null : address, now,
            all[0].TimeZone ?? BusinessProfile.DefaultTimeZone));
        if (all.FirstOrDefault(b => string.Equals(b.Code, branch.Code, StringComparison.OrdinalIgnoreCase)) is { } taken)
        {
            throw new PortalCatalogException($"The code {branch.Code} is already used by {taken.Name}.");
        }

        var account = await accounts.ForTenantAsync(actor.TenantId, cancellationToken);
        var offered = Services(account);
        var chosen = offered.Count == 1 ? offered : offered.Where(services.Contains).ToList();
        if (chosen.Count == 0)
        {
            throw new PortalCatalogException("Tick what this branch sells, at least one.");
        }

        if (account?.Plan is { MaxStores: { } max } plan
            && await store.ActiveBranchesAsync(actor.TenantId, cancellationToken) >= max)
        {
            throw new PortalCatalogException($"The {plan.Name} plan is for {max} {(max == 1 ? "branch" : "branches")}. Ask your provider for a bigger plan.");
        }

        var payload = JsonSerializer.Serialize(BusinessAdministrationHandler.BranchPayload(branch), JsonSerializerOptions.Web);
        // A kind the business doesn't have is off too, so buying it later doesn't bring it into this branch by itself.
        if (!await store.AddBranchAsync(actor.TenantId, actor.UserId, new PortalMasterWrite("branch", id, null, 0, branch.RowVersion, payload),
                PlanFeatures.SellingModules.ToDictionary(m => m, chosen.Contains), now, cancellationToken))
        {
            throw new PortalCatalogException("The branch could not be added. Try again.");
        }

        await audit.WriteAsync(actor.TenantId, actor.UserId, "branch.added", $"{branch.Code} {branch.Name}: {string.Join(", ", chosen)}", cancellationToken);
    }

    public async Task<PortalBranchEdit> GetAsync(PortalActor actor, Guid id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (found, p) = await FindAsync(actor, id, cancellationToken);
        return new PortalBranchEdit(id, found.RowVersion, Text(p, "code") ?? "?", Text(p, "name") ?? "?", Text(p, "address"));
    }

    public async Task SaveAsync(PortalActor actor, Guid id, long rowVersion, string? name, string? address, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (found, p) = await FindAsync(actor, id, cancellationToken);
        const string changedMeanwhile = "This branch was changed on a counter while you were editing. Open it again and redo your change.";
        if (found.RowVersion != rowVersion)
        {
            throw new PortalCatalogException(changedMeanwhile);
        }

        var now = clock.UtcNow;
        var made = Rule(() => new Branch(id, actor.TenantId, Text(p, "code") ?? string.Empty, name ?? string.Empty, string.IsNullOrWhiteSpace(address) ? null : address, now));
        var (oldName, oldAddress) = (Text(p, "name"), Text(p, "address"));
        if (made.Name == oldName && made.Address == oldAddress)
        {
            return;
        }

        var version = found.RowVersion + 1;
        p["name"] = made.Name;
        p["address"] = made.Address;
        p["rowVersion"] = version;
        p["updatedAt"] = now;
        if (!await store.SaveAsync(actor.TenantId, actor.UserId, [new PortalMasterWrite("branch", id, null, found.RowVersion, version, p.ToJsonString())], now, cancellationToken))
        {
            throw new PortalCatalogException(changedMeanwhile);
        }

        await audit.WriteAsync(actor.TenantId, actor.UserId, "branch.edited",
            $"{made.Code}: {(made.Name == oldName ? "address" : $"name '{oldName}' to '{made.Name}'")}", cancellationToken);
    }

    private async Task<(PortalMasterRecord Record, JsonObject Payload)> FindAsync(PortalActor actor, Guid id, CancellationToken ct)
    {
        var found = await store.MasterAsync(actor.TenantId, "branch", id, ct) ?? throw new PortalNotFoundException("That branch is not in your business.");
        return (found, JsonNode.Parse(found.PayloadJson)!.AsObject());
    }

    /// <summary>The devices' own rules, in the portal's words ("Store code" in older texts of the domain).</summary>
    private static Branch Rule(Func<Branch> make)
    {
        try
        {
            return make();
        }
        catch (DomainException ex)
        {
            throw new PortalCatalogException(ex.Message.Replace("Store ", "Branch ", StringComparison.Ordinal));
        }
    }

    private static string? Text(JsonObject p, string name) => p[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
