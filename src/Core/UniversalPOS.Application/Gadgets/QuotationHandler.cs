using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Identity;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Gadgets;

/// <param name="Id">Null = a new one.</param>
/// <param name="ValidUntil">Null = the usual number of days from today.</param>
public sealed record SaveQuotationCommand(Guid? Id, bool IsPackage, string Title, Guid? CustomerId, string? CustomerName, string? Phone, DateOnly? ValidUntil,
    string? Notes, IReadOnlyList<AgreedLineInput> Lines, Guid? ApprovalId = null);

public sealed record QuotationRow(Guid Id, string Number, bool IsPackage, string Title, string? CustomerName, QuotationStatus Status, string StatusText,
    decimal Total, int Items, DateTimeOffset UpdatedLocal);

/// <param name="Short">Per line, what is missing in stock now; empty when all of it is here.</param>
public sealed record QuotationView(QuotationRow Row, Guid? CustomerId, string? Phone, DateOnly? ValidUntil, string? Notes, string? PreparedBy, string? SaleNumber,
    IReadOnlyList<AgreedLine> Lines, IReadOnlyList<string> Short, bool PricesHold);

/// <summary>Quotations, PC builds by part, and ready-made packages (docs/SPRINT-14.md §3). No stock and no money moves here.</summary>
public sealed class QuotationHandler(
    IAuthorizationService authorization,
    PermissionResolver resolver,
    GadgetSupport support,
    GadgetSales sales,
    IGadgetRepository gadgets,
    IDocumentNumberer numberer,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IIdGenerator ids)
{
    public const string QuotationPrefix = "QTN";
    public const string PackagePrefix = "PKG";

    public async Task<IReadOnlyList<QuotationRow>> ListAsync(bool packages, string? text = null, bool openOnly = true, int take = 200,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var place = await support.PlaceAsync(actor, cancellationToken);
        return (await gadgets.ListQuotationsAsync(actor.TenantId, actor.BranchId, packages, text, openOnly, Math.Clamp(take, 1, 500), cancellationToken))
            .Select(q => Row(q, place)).ToList();
    }

    public async Task<QuotationView> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var q = await LoadAsync(actor, id, cancellationToken);
        var place = await support.PlaceAsync(actor, cancellationToken);
        var wanted = q.Lines.Where(l => l.TracksStock).GroupBy(l => l.ProductId).ToList();
        var held = await support.HeldAsync(actor.BranchId, null, cancellationToken);
        var onHand = await support.OnHandAsync(actor.BranchId, wanted.Select(g => g.Key).ToList(), cancellationToken);
        var missing = wanted.Select(g => (g.First().Name, Free: onHand.GetValueOrDefault(g.Key) - held.GetValueOrDefault(g.Key), Need: g.Sum(l => l.QuantityInBase)))
            .Where(x => x.Free < x.Need).Select(x => $"{x.Name}: {Math.Max(0, x.Free):0.###} of {x.Need:0.###} in stock").ToList();
        return new QuotationView(Row(q, place), q.CustomerId, q.Phone, q.ValidUntil, q.Notes, q.PreparedBy, q.SaleNumber, q.Lines, missing,
            q.PricesHoldOn(place.Today));
    }

    /// <summary>The items as a cart for the till.</summary>
    public async Task<IReadOnlyList<CartLineInput>> CartAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var q = await LoadAsync(actor, id, cancellationToken);
        return q.Status == QuotationStatus.Open ? GadgetSupport.CartLines(q.Lines)
            : throw new ValidationException($"{q.Number} is closed. Make a copy to sell it again.");
    }

    public async Task<Guid> SaveAsync(SaveQuotationCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var asked = authorization.RequireSignedIn();
        var q = command.Id is { } id ? await LoadAsync(asked, id, cancellationToken) : null;
        if (q is null)
        {
            await support.EnsureOnAsync(asked.TenantId, cancellationToken);
        }

        var place = await support.PlaceAsync(asked, cancellationToken);

        // Prices given earlier stay good only while the quotation holds; a renewed one starts from today's prices.
        var (lines, below) = await support.LinesAsync(asked, command.Lines, q is not null && q.PricesHoldOn(place.Today) ? q.Lines : null, cancellationToken);
        var actor = await ApprovalRules.EnsureAllAsync(authorization, resolver,
            below ? [Permissions.SalesPriceOverride, Permissions.QuotesManage] : [Permissions.QuotesManage], command.ApprovalId, cancellationToken);
        var settings = await support.SettingsAsync(actor.TenantId, cancellationToken);
        var isPackage = q?.IsPackage ?? command.IsPackage;
        DateOnly? until = isPackage ? null : command.ValidUntil ?? place.Today.AddDays(settings.QuotationDays);
        if (until < place.Today)
        {
            throw new ValidationException("Choose a day from today on for the prices to hold.");
        }

        // A quotation doesn't keep units for the customer; that is a reservation.
        lines = lines.Select(l => l with { Serials = null }).ToList();
        var preparedBy = await support.NameAsync(actor.UserId, cancellationToken);
        var now = support.Now;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var created = q is null;
            if (q is null)
            {
                var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, isPackage ? PackagePrefix : QuotationPrefix, ct);
                q = Rule(() => new Quotation(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, number, isPackage, now, actor.UserId));
            }

            Rule(() => q.Edit(command.Title, command.CustomerId, command.CustomerName, command.Phone, until, command.Notes, preparedBy, lines, now));
            if (created)
            {
                gadgets.Add(q);
            }

            await sales.SendAsync(q, ct);
            await auditLog.AppendAsync(Audit(actor, created ? "quotes.created" : "quotes.changed", "quotation", q.Id, new { q.Number, q.Title, q.Total,
                items = lines.Select(l => new { l.Sku, l.Quantity, l.Price }) }), ct);
        }, cancellationToken);
        return q!.Id;
    }

    /// <summary>A new open quotation or package with the same items at today's prices.</summary>
    public async Task<Guid> CopyAsync(Guid id, bool asPackage, string? title = null, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var q = await LoadAsync(authorization.RequireSignedIn(), id, cancellationToken);

        // Service fees have no store price of their own, so their price comes along.
        return await SaveAsync(new SaveQuotationCommand(null, asPackage, title ?? q.Title, asPackage ? null : q.CustomerId, asPackage ? null : q.CustomerName,
            asPackage ? null : q.Phone, null, q.Notes, q.Lines.Select(l => new AgreedLineInput(l.ProductId, l.UnitId, l.Quantity, l.TracksStock ? null : l.Price,
                l.Slot)).ToList(), approvalId), cancellationToken);
    }

    public async Task CancelAsync(Guid id, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.QuotesManage, approvalId, cancellationToken);
        var q = await LoadAsync(actor, id, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            Rule(() => q.Cancel(support.Now));
            await sales.SendAsync(q, ct);
            await auditLog.AppendAsync(Audit(actor, "quotes.cancelled", "quotation", q.Id, new { q.Number, q.Title }), ct);
        }, cancellationToken);
    }

    public async Task<ReceiptDocument> PrintAsync(Guid id, PaperWidth width, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        return GadgetDocuments.Quotation(await support.PlaceAsync(actor, cancellationToken), await LoadAsync(actor, id, cancellationToken), width);
    }

    private async Task<Quotation> LoadAsync(Actor actor, Guid id, CancellationToken ct) =>
        await gadgets.GetQuotationAsync(id, ct) is { } q && q.TenantId == actor.TenantId && (q.IsPackage || q.BranchId == actor.BranchId)
            ? q
            : throw new ValidationException("Quotation not found.");

    private static QuotationRow Row(Quotation q, StorePlace place) => new(q.Id, q.Number, q.IsPackage, q.Title, q.CustomerName, q.Status,
        q.Status switch
        {
            QuotationStatus.Sold => $"Sold {q.SaleNumber}",
            QuotationStatus.Cancelled => "Cancelled",
            _ when q.IsPackage => "Package",
            _ when !q.PricesHoldOn(place.Today) => $"Ended {WarrantyDates.Day(q.ValidUntil!.Value)}",
            _ => $"Until {WarrantyDates.Day(q.ValidUntil!.Value)}",
        }, q.Total, q.Lines.Count, place.Local(q.UpdatedAt));
}
