using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Catalog;

/// <param name="IsSize">One size of a pack ("SACK 25 KG"), made when a product needed it: not offered as a unit to choose.</param>
public sealed record UnitItem(Guid Id, string Code, string Name, int DecimalPlaces, bool IsActive, bool IsSize = false);

/// <param name="Path">"Beverages › Soft drinks › Cola".</param>
public sealed record CategoryItem(Guid Id, string Name, Guid? ParentId, int Depth, string Path, bool IsActive,
    Domain.Gadgets.WarrantyTerms? Warranty = null, BusinessArea Areas = BusinessArea.None);

public sealed record BrandItem(Guid Id, string Name, bool IsActive);

/// <param name="CurrentRate">Fraction in force now (0.12 = 12 %).</param>
public sealed record TaxCategoryItem(Guid Id, string Code, string Name, TaxKind Kind, decimal CurrentRate);

public sealed record SaveUnitCommand(Guid? UnitId, string Code, string Name, int DecimalPlaces, Guid? ApprovalId = null);

/// <param name="Area">The service it is made in: it shows there before it has products (docs/SPRINT-39.md).</param>
public sealed record SaveCategoryCommand(Guid? CategoryId, string Name, Guid? ParentId, Guid? ApprovalId = null, BusinessArea? Area = null);

/// <summary>Warranty of the category's products (Sprint 14); nothing filled in = the parent category's.</summary>
public sealed record SetCategoryWarrantyCommand(Guid CategoryId, int? ReplaceDays, int? Months, Domain.Gadgets.WarrantyBy? By, Guid? ApprovalId = null);

public sealed record SaveBrandCommand(Guid? BrandId, string Name, Guid? ApprovalId = null);

public enum CatalogItemKind
{
    Unit = 1,
    Category = 2,
    Brand = 3,
}

public sealed record SetCatalogItemActiveCommand(CatalogItemKind Kind, Guid Id, bool Active, Guid? ApprovalId = null);

/// <summary>Units, categories, brands and tax categories. Anyone signed in may read; changes need catalog.manage.</summary>
public sealed class CatalogSetupHandler(
    IAuthorizationService authorization,
    IUnitRepository units,
    ICategoryRepository categories,
    IBrandRepository brands,
    ITaxRepository taxes,
    IProductRepository products,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public async Task<IReadOnlyList<UnitItem>> ListUnitsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await units.ListAsync(actor.TenantId, cancellationToken))
            .OrderBy(u => u.Code, StringComparer.Ordinal)
            .Select(u => new UnitItem(u.Id, u.Code, u.Name, u.DecimalPlaces, u.IsActive, PackSizes.Read(u.Code, u.Name) is not null))
            .ToList();
    }

    public async Task<IReadOnlyList<CategoryItem>> ListCategoriesAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return ToItems(await categories.ListAsync(actor.TenantId, cancellationToken));
    }

    public async Task<IReadOnlyList<BrandItem>> ListBrandsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await brands.ListAsync(actor.TenantId, cancellationToken))
            .OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(b => new BrandItem(b.Id, b.Name, b.IsActive))
            .ToList();
    }

    public async Task<IReadOnlyList<TaxCategoryItem>> ListTaxCategoriesAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var rates = await taxes.ListRatesAsync(actor.TenantId, cancellationToken);
        var now = clock.UtcNow;
        return (await taxes.ListCategoriesAsync(actor.TenantId, cancellationToken))
            .OrderBy(t => t.Kind)
            .Select(t => new TaxCategoryItem(t.Id, t.Code, t.Name, t.Kind,
                TaxRate.InForce(rates.Where(r => r.TaxCategoryId == t.Id), now)?.Rate ?? 0m))
            .ToList();
    }

    public async Task<Guid> SaveUnitAsync(SaveUnitCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var all = await units.ListAsync(actor.TenantId, cancellationToken);
        var now = clock.UtcNow;
        UnitOfMeasure unit;
        if (command.UnitId is { } id)
        {
            unit = all.FirstOrDefault(u => u.Id == id) ?? throw new ValidationException("Unit not found.");
            Rule(() => unit.Update(command.Name, command.DecimalPlaces, now));
        }
        else
        {
            var size = PackSizes.Read(command.Code ?? string.Empty, command.Name ?? string.Empty) is not null; // from a backup of another business
            unit = Rule(() => new UnitOfMeasure(size ? SeedIds.Unit(actor.TenantId, command.Code!) : ids.NewId(), actor.TenantId, command.Code!, command.Name!, command.DecimalPlaces, now, actor.UserId));
            if (all.Any(u => u.Code == unit.Code))
            {
                throw new ValidationException($"A unit with code {unit.Code} already exists.");
            }
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (command.UnitId is null)
            {
                units.Add(unit);
            }

            await outbox.EnqueueAsync(CatalogEvents.UnitUpserted, "unit", unit.Id, CatalogPayloads.Unit(unit), ct);
            await auditLog.AppendAsync(Audit(actor, command.UnitId is null ? "unit.created" : "unit.updated", "unit", unit.Id,
                new { unit.Code, unit.Name, unit.DecimalPlaces }), ct);
        }, cancellationToken);
        return unit.Id;
    }

    public async Task<Guid> SaveCategoryAsync(SaveCategoryCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var all = await categories.ListAsync(actor.TenantId, cancellationToken);
        var parent = command.ParentId is { } pid
            ? all.FirstOrDefault(c => c.Id == pid) ?? throw new ValidationException("Parent category not found.")
            : null;
        var now = clock.UtcNow;
        Category category;
        if (command.CategoryId is { } id)
        {
            category = all.FirstOrDefault(c => c.Id == id) ?? throw new ValidationException("Category not found.");
            Rule(() => category.Rename(command.Name, now));
            if (category.ParentId != parent?.Id)
            {
                if (parent is not null && IsDescendant(all, parent.Id, category.Id))
                {
                    throw new ValidationException("A category can't be moved under its own sub-category.");
                }

                Rule(() => category.Move(parent, all.Any(c => c.ParentId == category.Id), now));
            }
        }
        else if (command.Area is { } joins && all.FirstOrDefault(c => c.ParentId == parent?.Id && c.Name.Equals(command.Name.Trim(), StringComparison.CurrentCultureIgnoreCase)) is { } known)
        {
            // Another service already has it: one category, used in both, instead of two with the same name.
            category = known;
            category.SetAreas(known.Areas | joins, now);
            category.SetActive(true, now);
            command = command with { CategoryId = known.Id };
        }
        else
        {
            category = Rule(() => new Category(ids.NewId(), actor.TenantId, command.Name, parent, now, actor.UserId));
            if (command.Area is { } area)
            {
                category.SetAreas(area, now);
            }
        }

        if (all.Any(c => c.Id != category.Id && c.ParentId == category.ParentId
                         && string.Equals(c.Name, category.Name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new ValidationException($"There is already a category called {category.Name} here.");
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (command.CategoryId is null)
            {
                categories.Add(category);
            }

            await outbox.EnqueueAsync(CatalogEvents.CategoryUpserted, "category", category.Id, CatalogPayloads.Category(category), ct);
            await auditLog.AppendAsync(Audit(actor, command.CategoryId is null ? "category.created" : "category.updated", "category",
                category.Id, new { category.Name, category.ParentId }), ct);
        }, cancellationToken);
        return category.Id;
    }

    public async Task SetCategoryWarrantyAsync(SetCategoryWarrantyCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var category = (await categories.ListAsync(actor.TenantId, cancellationToken)).FirstOrDefault(c => c.Id == command.CategoryId)
                       ?? throw new ValidationException("Category not found.");
        var warranty = Rule(() => Domain.Gadgets.WarrantyTerms.From(command.ReplaceDays, command.Months, command.By));
        if (category.Warranty == warranty)
        {
            return;
        }

        category.SetWarranty(warranty, clock.UtcNow);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await outbox.EnqueueAsync(CatalogEvents.CategoryUpserted, "category", category.Id, CatalogPayloads.Category(category), ct);
            await auditLog.AppendAsync(Audit(actor, "category.warranty_updated", "category", category.Id,
                new { category.Name, command.ReplaceDays, command.Months, By = command.By?.ToString() }), ct);
        }, cancellationToken);
    }

    public async Task<Guid> SaveBrandAsync(SaveBrandCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var all = await brands.ListAsync(actor.TenantId, cancellationToken);
        var now = clock.UtcNow;
        Brand brand;
        if (command.BrandId is { } id)
        {
            brand = all.FirstOrDefault(b => b.Id == id) ?? throw new ValidationException("Brand not found.");
            Rule(() => brand.Rename(command.Name, now));
        }
        else
        {
            brand = Rule(() => new Brand(ids.NewId(), actor.TenantId, command.Name, now, actor.UserId));
        }

        if (all.Any(b => b.Id != brand.Id && string.Equals(b.Name, brand.Name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new ValidationException($"Brand {brand.Name} already exists.");
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (command.BrandId is null)
            {
                brands.Add(brand);
            }

            await outbox.EnqueueAsync(CatalogEvents.BrandUpserted, "brand", brand.Id, CatalogPayloads.Brand(brand), ct);
            await auditLog.AppendAsync(Audit(actor, command.BrandId is null ? "brand.created" : "brand.updated", "brand", brand.Id,
                new { brand.Name }), ct);
        }, cancellationToken);
        return brand.Id;
    }

    /// <summary>Deactivates or reactivates a unit, category or brand. A unit still used by an active product stays active.</summary>
    public async Task SetActiveAsync(SetCatalogItemActiveCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        var now = clock.UtcNow;
        Func<CancellationToken, Task> write;
        switch (command.Kind)
        {
            case CatalogItemKind.Unit:
                var unit = (await units.ListAsync(actor.TenantId, cancellationToken)).FirstOrDefault(u => u.Id == command.Id)
                           ?? throw new ValidationException("Unit not found.");
                if (!command.Active && (await products.ListAllAsync(actor.TenantId, cancellationToken))
                        .Any(p => p.IsActive && p.Units.Any(u => u.UnitId == unit.Id)))
                {
                    throw new ValidationException("Active products use this unit. Change or deactivate them first.");
                }

                unit.SetActive(command.Active, now);
                write = ct => outbox.EnqueueAsync(CatalogEvents.UnitUpserted, "unit", unit.Id, CatalogPayloads.Unit(unit), ct);
                break;
            case CatalogItemKind.Category:
                var category = (await categories.ListAsync(actor.TenantId, cancellationToken)).FirstOrDefault(c => c.Id == command.Id)
                               ?? throw new ValidationException("Category not found.");
                category.SetActive(command.Active, now);
                write = ct => outbox.EnqueueAsync(CatalogEvents.CategoryUpserted, "category", category.Id, CatalogPayloads.Category(category), ct);
                break;
            case CatalogItemKind.Brand:
                var brand = (await brands.ListAsync(actor.TenantId, cancellationToken)).FirstOrDefault(b => b.Id == command.Id)
                            ?? throw new ValidationException("Brand not found.");
                brand.SetActive(command.Active, now);
                write = ct => outbox.EnqueueAsync(CatalogEvents.BrandUpserted, "brand", brand.Id, CatalogPayloads.Brand(brand), ct);
                break;
            default:
                throw new ValidationException("Unknown item.");
        }

        var entity = command.Kind.ToString().ToLowerInvariant();
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await write(ct);
            await auditLog.AppendAsync(Audit(actor, $"{entity}.{(command.Active ? "activated" : "deactivated")}", entity, command.Id,
                new { command.Active }), ct);
        }, cancellationToken);
    }

    internal static IReadOnlyList<CategoryItem> ToItems(IReadOnlyList<Category> all)
    {
        var byId = all.ToDictionary(c => c.Id);
        string PathOf(Category c)
        {
            var names = new List<string>();
            for (Category? cur = c; cur is not null && names.Count < Category.MaxDepth; cur = cur.ParentId is { } p && byId.TryGetValue(p, out var parent) ? parent : null)
            {
                names.Insert(0, cur.Name);
            }

            return string.Join(" › ", names);
        }

        return all.Select(c => new CategoryItem(c.Id, c.Name, c.ParentId, c.Depth, PathOf(c), c.IsActive, c.Warranty, c.Areas))
            .OrderBy(c => c.Path, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static bool IsDescendant(IReadOnlyList<Category> all, Guid candidateId, Guid ancestorId)
    {
        var byId = all.ToDictionary(c => c.Id);
        for (var cur = byId.GetValueOrDefault(candidateId); cur is not null; cur = cur.ParentId is { } p ? byId.GetValueOrDefault(p) : null)
        {
            if (cur.Id == ancestorId)
            {
                return true;
            }
        }

        return false;
    }
}
