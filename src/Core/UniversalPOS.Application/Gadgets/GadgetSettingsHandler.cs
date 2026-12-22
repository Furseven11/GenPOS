using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Identity;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Gadgets;

public sealed record SaveGadgetSettingsCommand(IReadOnlyList<string> Lenders, IReadOnlyList<string> Slots, int QuotationDays, int ReservationDays,
    string DepositRule, bool AskSalesperson, Guid? ApprovalId = null);

public sealed record SalespersonChoice(Guid Id, string Name);

/// <param name="Id">The service item; its unit and price are looked up like any product's.</param>
public sealed record ServiceItem(Guid ProductId, Guid UnitId, string Name);

/// <summary>The module's own settings, the salesperson list, and the two service items "PC assembly" and "Repair labor" (docs/SPRINT-14.md §8).</summary>
public sealed class GadgetSettingsHandler(
    IAuthorizationService authorization,
    GadgetSupport support,
    IBusinessSettingsStore settings,
    IUserRepository users,
    IProductRepository products,
    IUnitRepository units,
    ITaxRepository taxes,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IClock clock)
{
    public const int MaxListItems = 30;

    public async Task<GadgetSettings> GetAsync(CancellationToken cancellationToken = default) =>
        await support.SettingsAsync(authorization.RequireSignedIn().TenantId, cancellationToken);

    /// <summary>Active users of the business, by name.</summary>
    public async Task<IReadOnlyList<SalespersonChoice>> SalespeopleAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await users.ListAsync(actor.TenantId, cancellationToken)).Where(u => u.Status == UserStatus.Active)
            .OrderBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase).Select(u => new SalespersonChoice(u.Id, u.DisplayName)).ToList();
    }

    public async Task SaveAsync(SaveGadgetSettingsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.BusinessEdit, command.ApprovalId, cancellationToken);
        if (command.QuotationDays is < 1 or > 365 || command.ReservationDays is < 1 or > 365)
        {
            throw new ValidationException("Days are 1 to 365.");
        }

        var rule = string.IsNullOrWhiteSpace(command.DepositRule) ? GadgetSettings.DefaultDepositRule : command.DepositRule.Trim();
        if (rule.Length > 500)
        {
            throw new ValidationException("The deposit rule is at most 500 characters.");
        }

        var before = await support.SettingsAsync(actor.TenantId, cancellationToken);
        var after = before with
        {
            Lenders = List(command.Lenders, "bank or lender", 60),
            Slots = List(command.Slots, "PC part", AgreedLine.SlotMaxLength),
            QuotationDays = command.QuotationDays,
            ReservationDays = command.ReservationDays,
            DepositRule = rule,
            AskSalesperson = command.AskSalesperson,
        };
        await unitOfWork.ExecuteAsync(ct => WriteAsync(actor, before, after, ct), cancellationToken);
    }

    public Task<ServiceItem> AssemblyAsync(CancellationToken cancellationToken = default) => ServiceAsync(assembly: true, cancellationToken);

    public Task<ServiceItem> LaborAsync(CancellationToken cancellationToken = default) => ServiceAsync(assembly: false, cancellationToken);

    /// <summary>
    /// The app's own service item, made the first time it is needed: VATable, the price typed on each document. The owner can
    /// give it a usual price in Products.
    /// </summary>
    private async Task<ServiceItem> ServiceAsync(bool assembly, CancellationToken cancellationToken)
    {
        var actor = authorization.RequireSignedIn();
        var (sku, name) = assembly ? (GadgetSettings.AssemblySku, "PC assembly") : (GadgetSettings.LaborSku, "Repair labor");
        var before = await support.SettingsAsync(actor.TenantId, cancellationToken);
        var id = (assembly ? before.AssemblyProductId : before.LaborProductId) ?? Catalog.SeedIds.For(actor.TenantId, "product:" + sku);
        var product = await products.GetAsync(id, cancellationToken) ?? await products.GetBySkuAsync(actor.TenantId, sku, cancellationToken);
        if (product is not null)
        {
            return product.IsActive ? new ServiceItem(product.Id, product.BaseUnitId, product.Name)
                : throw new ValidationException($"The {sku} \"{name}\" product is inactive. Turn it on in Products.");
        }

        await support.EnsureOnAsync(actor.TenantId, cancellationToken);
        var unit = (await units.ListAsync(actor.TenantId, cancellationToken)).FirstOrDefault(u => u.Code == "PC")
                   ?? throw new ValidationException("The PC unit is missing.");
        var tax = (await taxes.ListCategoriesAsync(actor.TenantId, cancellationToken)).FirstOrDefault(t => t.Code == DefaultTaxCategories.Vat)
                  ?? throw new ValidationException("The VAT tax category is missing.");
        var created = Rule(() => new Product(id, actor.TenantId, sku, name, name, ProductType.Service, unit.Id, tax.Id, null, null, true, clock.UtcNow, actor.UserId));
        await unitOfWork.ExecuteAsync(async ct =>
        {
            products.Add(created);
            await outbox.EnqueueAsync(Catalog.CatalogEvents.ProductCreated, "product", created.Id, Catalog.CatalogPayloads.Product(created), ct);
            await auditLog.AppendAsync(Audit(actor, "product.created", "product", created.Id, new { created.Sku, created.Name, builtIn = "gadgets" }), ct);
            await WriteAsync(actor, before, assembly ? before with { AssemblyProductId = created.Id } : before with { LaborProductId = created.Id }, ct);
        }, cancellationToken);
        return new ServiceItem(created.Id, created.BaseUnitId, created.Name);
    }

    private async Task WriteAsync(Actor actor, GadgetSettings before, GadgetSettings after, CancellationToken ct)
    {
        await settings.SaveAsync(actor.TenantId, GadgetSettings.Key, after, actor.UserId, ct);
        await outbox.EnqueueAsync(GadgetEvents.SettingsUpdated, "gadget_settings", actor.TenantId, new { actor.TenantId, Settings = after }, ct);
        await auditLog.AppendAsync(Audit(actor, GadgetEvents.SettingsUpdated, "gadget_settings", actor.TenantId, after, before), ct);
    }

    private static IReadOnlyList<string> List(IReadOnlyList<string>? values, string what, int maxLength)
    {
        var list = (values ?? []).Select(v => v.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return list.Count == 0 ? throw new ValidationException($"Enter at least one {what}.")
            : list.Count > MaxListItems ? throw new ValidationException($"At most {MaxListItems} on each list.")
            : list.Any(v => v.Length > maxLength) ? throw new ValidationException($"A {what} has at most {maxLength} characters.")
            : list;
    }
}
