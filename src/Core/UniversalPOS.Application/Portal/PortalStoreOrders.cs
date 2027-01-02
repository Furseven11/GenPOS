using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.StoreOrders;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.Application.Portal;

public sealed record PortalPoster(Guid Id, Guid BranchId, string Name, string Code, bool Enabled, int OrdersLast30Days)
{
    /// <summary>Printed on the poster, so the owner knows which paper to take down.</summary>
    public string Ending => Code[^5..];
}

/// <summary>One branch with its QR orders.</summary>
/// <param name="Counters">The counters of the branch that can get them.</param>
public sealed record PortalOrderBranch(Guid Id, string Name, string? Address, StoreOrderSettings Settings, long RowVersion, IReadOnlyList<PortalDevice> Counters,
    IReadOnlyList<PortalPoster> Posters)
{
    public PortalDevice? Counter => Counters.FirstOrDefault(c => c.Id == Settings.CounterId);

    /// <summary>Its app is too old to get orders.</summary>
    public bool NeedsUpdate => Counter is { } c && !PortalStoreOrdersHandler.CanTakeOrders(c);
}

public interface IPortalStoreOrders
{
    Task<IReadOnlyDictionary<Guid, (StoreOrderSettings Settings, long RowVersion)>> SettingsAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, string?>> AddressesAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalPoster>> PostersAsync(Guid tenantId, DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <returns>False when they were changed in the meantime.</returns>
    Task<bool> SaveAsync(Guid tenantId, Guid userId, Guid branchId, long rowVersion, StoreOrderSettings settings, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task AddPosterAsync(Guid tenantId, Guid userId, Guid id, Guid branchId, string name, string code, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task SwitchPosterAsync(Guid tenantId, Guid id, bool enabled, CancellationToken cancellationToken = default);
}

/// <summary>QR orders of the Store on the owner's portal (docs/SPRINT-48.md): which branches take them, when, at which counter, and the posters.</summary>
public sealed class PortalStoreOrdersHandler(IPortalStoreOrders store, IPortalQueries queries, IPortalAuditLog audit, IClock clock, IAccountStore accounts)
{
    /// <summary>The first app that can get QR orders.</summary>
    public static readonly Version FirstApp = new(0, 49, 0);

    public const int MaxPosters = 30;

    public static bool CanTakeOrders(PortalDevice counter)
    {
        ArgumentNullException.ThrowIfNull(counter);
        return Version.TryParse(counter.AppVersion, out var app) && app >= FirstApp;
    }

    /// <summary>The branches with the Store service, by name.</summary>
    public async Task<IReadOnlyList<PortalOrderBranch>> ListAsync(PortalActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var now = clock.UtcNow;
        var branches = await queries.StoresAsync(actor.TenantId, cancellationToken);
        var services = await PortalBusinesses.ActiveAsync(accounts, actor.TenantId, branches, now, cancellationToken);
        var counters = (await queries.DevicesAsync(actor.TenantId, cancellationToken)).Where(d => !d.IsBlocked).ToLookup(d => d.StoreId);
        var settings = await store.SettingsAsync(actor.TenantId, cancellationToken);
        var addresses = await store.AddressesAsync(actor.TenantId, cancellationToken);
        var posters = (await store.PostersAsync(actor.TenantId, now - ICloudStoreOrders.CountedFor, cancellationToken)).ToLookup(p => p.BranchId);
        return branches.Where(b => services.GetValueOrDefault(b.Id).HasFlag(BusinessArea.Store)).OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(b =>
            {
                var (own, version) = settings.GetValueOrDefault(b.Id, (StoreOrderSettings.Default, 0));
                return new PortalOrderBranch(b.Id, b.Name, addresses.GetValueOrDefault(b.Id), own, version, counters[b.Id].OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                    posters[b.Id].ToList());
            }).ToList();
    }

    public async Task<PortalOrderBranch> GetAsync(PortalActor actor, Guid branchId, CancellationToken cancellationToken = default) =>
        (await ListAsync(actor, cancellationToken)).FirstOrDefault(b => b.Id == branchId) ?? throw new PortalNotFoundException("That branch does not sell from a Store in your business.");

    public async Task SaveAsync(PortalActor actor, Guid branchId, long rowVersion, StoreOrderSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await PortalPlan.EnsureCentralAsync(accounts, actor, cancellationToken);
        var branch = await GetAsync(actor, branchId, cancellationToken);
        var made = PortalNewProductHandler.Rule(settings.Validate);
        if (made.CounterId is { } id && branch.Counters.FirstOrDefault(c => c.Id == id) is var counter
            && (counter is null || (made.Enabled && !CanTakeOrders(counter))))
        {
            throw new PortalCatalogException(counter is null ? "That counter is not in use in this branch."
                : $"Update the app on {counter.Name} to {FirstApp} or later first. Older versions can't get QR orders.");
        }

        if (made == branch.Settings)
        {
            return;
        }

        if (!await store.SaveAsync(actor.TenantId, actor.UserId, branchId, rowVersion, made, clock.UtcNow, cancellationToken))
        {
            throw new PortalCatalogException("These settings were changed while you were editing. Open the branch again and redo your change.");
        }

        await audit.WriteAsync(actor.TenantId, actor.UserId, "qr_orders.saved", $"{branch.Name}: {(made.Enabled ? "on" : "off")}, {Hour(made.OpensAt)} to {Hour(made.ClosesAt)}",
            cancellationToken);
    }

    /// <param name="id">Made with the page, so a form sent twice adds one poster.</param>
    public async Task AddPosterAsync(PortalActor actor, Guid branchId, Guid id, string? name, CancellationToken cancellationToken = default)
    {
        await PortalPlan.EnsureCentralAsync(accounts, actor, cancellationToken);
        var branch = await GetAsync(actor, branchId, cancellationToken);
        var clean = PortalNewProductHandler.Rule(() => StoreOrderSettings.PosterName(name));
        if (id == Guid.Empty)
        {
            throw new PortalCatalogException("Open the page again and redo it.");
        }

        if (branch.Posters.Any(p => p.Id == id))
        {
            return;
        }

        if (branch.Posters.Any(p => p.Enabled && string.Equals(p.Name, clean, StringComparison.OrdinalIgnoreCase)))
        {
            throw new PortalCatalogException($"{clean} is already a poster of this branch. Give this one another name.");
        }

        if (branch.Posters.Count >= MaxPosters)
        {
            throw new PortalCatalogException($"A branch can have {MaxPosters} posters. Turn one on again instead of adding a new one.");
        }

        var code = OrderLinkCode.New();
        await store.AddPosterAsync(actor.TenantId, actor.UserId, id, branchId, clean, code, clock.UtcNow, cancellationToken);
        await audit.WriteAsync(actor.TenantId, actor.UserId, "qr_poster.added", $"{branch.Name}: {clean} ({code[^5..]})", cancellationToken);
    }

    public async Task SwitchPosterAsync(PortalActor actor, Guid branchId, Guid posterId, bool enabled, CancellationToken cancellationToken = default)
    {
        await PortalPlan.EnsureCentralAsync(accounts, actor, cancellationToken);
        var branch = await GetAsync(actor, branchId, cancellationToken);
        var poster = branch.Posters.FirstOrDefault(p => p.Id == posterId) ?? throw new PortalCatalogException("That poster is not in this branch.");
        if (poster.Enabled == enabled)
        {
            return;
        }

        await store.SwitchPosterAsync(actor.TenantId, posterId, enabled, cancellationToken);
        await audit.WriteAsync(actor.TenantId, actor.UserId, enabled ? "qr_poster.on" : "qr_poster.off", $"{branch.Name}: {poster.Name} ({poster.Ending})", cancellationToken);
    }

    /// <summary>"7:00 AM" of minutes after midnight.</summary>
    public static string Hour(int minutes) => DateTime.MinValue.AddMinutes(minutes).ToString("h:mm tt", CultureInfo.InvariantCulture);
}
