using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Application.Licensing;

/// <param name="IsOn">What the screen shows switched on.</param>
/// <param name="Locked">Why it can't be switched on (off for the store on the portal); null = the user's choice.</param>
public sealed record StoreModuleRow(string Module, bool IsOn, string? Locked);

/// <param name="Rows">What the business has; a service that is not in its plan is left out.</param>
/// <param name="HasMore">There are services that are not in the plan.</param>
/// <param name="Asked">False until the store answered "What does this store sell?" once.</param>
public sealed record StoreModulesView(IReadOnlyList<StoreModuleRow> Rows, bool Asked, bool HasMore = false);

public sealed record SaveStoreModulesCommand(StoreModuleChoice Choice, Guid? ApprovalId = null);

/// <summary>
/// "What does this store sell?" on the device (docs/SPRINT-12.md §1). The answer decides which screens show and which new sales
/// are taken; it deletes nothing, and turning a kind back on brings everything back.
/// </summary>
public sealed class StoreModulesHandler(
    IAuthorizationService authorization,
    LicenceGate licences,
    IFoodSettingsRepository foodSettings,
    IBusinessSettingsStore settings,
    IOpenOrderRepository orders,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog)
{
    public const string ModulesUpdated = "settings.modules.updated";

    /// <summary>What works on this device right now, for the menu and the screens.</summary>
    public async Task<ActiveModules> ActiveAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return await licences.ModulesAsync(foodSettings, actor.TenantId, cancellationToken);
    }

    public async Task<StoreModulesView> GetAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var saved = await licences.ChosenModulesAsync(actor.TenantId, cancellationToken);
        var active = await licences.ModulesAsync(foodSettings, actor.TenantId, cancellationToken);
        var licence = await licences.GetAsync(cancellationToken);
        (string Module, bool On)[] all =
        [
            (PlanFeatures.Store, active.Store), (PlanFeatures.Gadgets, active.Gadgets), (PlanFeatures.Food, active.Food), (PlanFeatures.FastFood, active.FastFood),
            (PlanFeatures.EServices, active.EServices),
        ];
        var rows = all.Where(m => licence?.Bought(m.Module) ?? true)
            .Select(m => new StoreModuleRow(m.Module, m.On, licence?.IsOffForStore(m.Module) == true ? "Switched off for this branch on the portal." : null)).ToList();
        return new StoreModulesView(rows, saved is not null, rows.Count < all.Length);
    }

    public async Task SaveAsync(SaveStoreModulesCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.BusinessEdit, command.ApprovalId, cancellationToken);
        var c = command.Choice;
        if (!c.SellsSomething)
        {
            throw new ValidationException("Choose at least one kind of selling: store, computers and gadgets, carinderia, or fast food and café.");
        }

        var before = await licences.ModulesAsync(foodSettings, actor.TenantId, cancellationToken);
        foreach (var module in new[] { (PlanFeatures.Store, c.Store, before.Store), (PlanFeatures.Food, c.Food, before.Food),
                     (PlanFeatures.FastFood, c.FastFood, before.FastFood), (PlanFeatures.EServices, c.EServices, before.EServices),
                     (PlanFeatures.Gadgets, c.Gadgets, before.Gadgets) })
        {
            if (module.Item2 && !module.Item3)
            {
                await licences.EnsureFeatureAsync(module.Item1, cancellationToken);
            }
        }

        if (before.Food && !c.Food && (await orders.ListOpenAsync(actor.DeviceId, cancellationToken)).Count is > 0 and var open)
        {
            throw new ValidationException($"{open} carinderia order{(open == 1 ? " is" : "s are")} still open. Pay or cancel {(open == 1 ? "it" : "them")} first.");
        }

        var saved = await settings.GetAsync<StoreModuleSettings>(actor.TenantId, StoreModuleSettings.Key, cancellationToken);
        var stores = new Dictionary<Guid, StoreModuleChoice>(saved?.Stores ?? new Dictionary<Guid, StoreModuleChoice>()) { [actor.BranchId] = c };
        var updated = new StoreModuleSettings(stores);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await settings.SaveAsync(actor.TenantId, StoreModuleSettings.Key, updated, actor.UserId, ct);
            await outbox.EnqueueAsync(ModulesUpdated, "store_modules", actor.BranchId, new { actor.TenantId, actor.BranchId, Choice = c }, ct);
            await auditLog.AppendAsync(new AuditEntry(ModulesUpdated, "store_modules", actor.BranchId, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, AuditJson.Of(before), AuditJson.Of(new { values = c, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }
}
