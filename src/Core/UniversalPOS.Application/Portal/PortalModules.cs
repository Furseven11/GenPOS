using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Application.Portal;

/// <param name="Bought">False: the page leaves it out, and it can't be switched on.</param>
/// <param name="EndsAt">The day an added module ends; null = no end.</param>
/// <param name="Stopped">Switched off by the provider for every client for now (Sprint 17). Each store keeps its own switch.</param>
public sealed record PortalModule(string Module, string Name, bool Bought, DateTimeOffset? EndsAt, bool Stopped = false);

public sealed record PortalStoreModules(Guid StoreId, string StoreName, string StoreCode, IReadOnlySet<string> Off);

public sealed record PortalModulesView(IReadOnlyList<PortalModule> Modules, IReadOnlyList<PortalStoreModules> Stores, string? PlanName);

/// <summary>
/// The portal's "Stores and modules" page (docs/SPRINT-12.md §1): which of the bought modules each store uses. Devices take a
/// change with their next upload. Nothing is deleted when a module is switched off.
/// </summary>
public sealed class PortalModulesHandler(IPortalQueries queries, IAccountStore accounts, IPortalAuditLog audit, IClock clock)
{
    public async Task<PortalModulesView> GetAsync(PortalActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var account = await accounts.ForTenantAsync(actor.TenantId, cancellationToken);
        var now = clock.UtcNow;
        var modules = PlanFeatures.StoreModules.Select(m => new PortalModule(m, PlanFeatures.Describe(m), account?.Bought(m, now) ?? true,
            account?.ModuleList.FirstOrDefault(x => x.Module == m) is { } own && own.IsActive(now) ? own.EndsAt : null, account?.IsStopped(m) == true)).ToList();
        var off = (await accounts.StoreModulesOffAsync(actor.TenantId, cancellationToken)).ToLookup(x => x.BranchId, x => x.Module);
        var stores = (await queries.StoresAsync(actor.TenantId, cancellationToken))
            .Select(s => new PortalStoreModules(s.Id, s.Name, s.Code, off[s.Id].ToHashSet(StringComparer.Ordinal))).ToList();
        return new PortalModulesView(modules, stores, account?.Plan.Name);
    }

    /// <summary>Saves one store's switches. Modules that are not bought keep the switch they had.</summary>
    public async Task SaveAsync(PortalActor actor, Guid storeId, IReadOnlySet<string> on, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(on);
        var view = await GetAsync(actor, cancellationToken);
        var store = view.Stores.FirstOrDefault(s => s.StoreId == storeId) ?? throw new PortalNotFoundException("That branch is not in your business.");
        var bought = view.Modules.Where(m => m.Bought && !m.Stopped).Select(m => m.Module).ToList();
        if (!PlanFeatures.SellingModules.Any(m => bought.Contains(m) && on.Contains(m)))
        {
            throw new PortalCatalogException($"{store.StoreName} needs at least one kind of selling switched on.");
        }

        var changed = bought.Where(m => on.Contains(m) == store.Off.Contains(m)).ToList();
        if (changed.Count == 0)
        {
            return;
        }

        await accounts.SetStoreModulesAsync(actor.TenantId, storeId, bought.ToDictionary(m => m, on.Contains), clock.UtcNow, cancellationToken);
        await audit.WriteAsync(actor.TenantId, actor.UserId, "modules.changed",
            $"{store.StoreCode}: {string.Join(", ", changed.Select(m => $"{m} {(on.Contains(m) ? "on" : "off")}"))}", cancellationToken);
    }
}
