using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;

namespace UniversalPOS.Application.Portal;

/// <summary>
/// Unfinished deliveries (docs/SPRINT-32.md): scan everything now, type quantity and cost later, also on another device. Kept on the server
/// while typing, so a phone that closes the page loses nothing.
/// </summary>
public sealed class PortalDraftHandler(IPortalDraftStore drafts, IAccountStore accounts, IClock clock)
{
    /// <summary>More than anybody has open; it only stops a page gone wrong from filling the server.</summary>
    public const int MaxDrafts = 50;
    private const int MaxText = 300;

    /// <summary>One line can hold every serial number a delivery takes, two IMEIs each.</summary>
    private const int MaxSerials = PortalSerials.MaxAtOnce * 40;

    public Task<IReadOnlyList<PortalDeliveryDraft>> ListAsync(PortalActor actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return drafts.ListAsync(actor.TenantId, ct);
    }

    public Task<PortalDeliveryDraft?> FindAsync(PortalActor actor, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return drafts.FindAsync(actor.TenantId, id, ct);
    }

    /// <param name="page">Made with the page; <paramref name="basis"/> is the page that kept what this one opened.</param>
    /// <returns>False when there is nothing on it to keep.</returns>
    public async Task<bool> KeepAsync(PortalActor actor, Guid id, Guid page, Guid? basis, PortalDraftContent content, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(content);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        if (id == Guid.Empty || page == Guid.Empty)
        {
            throw new PortalCatalogException("Open the page again and retry.");
        }

        var lines = content.Lines.Take(PortalStockHandler.MaxLines).Select(l => new PortalDraftLine(Cut(l.Item), Cut(l.Quantity), Cut(l.Cost), Cut(l.Remark), Cut(l.Serials, MaxSerials), Cut(l.Expires, 10)))
            .Where(l => l.Item.Length + l.Expires.Length + l.Quantity.Length + l.Cost.Length + l.Remark.Length + l.Serials.Length > 0).ToList();
        var known = await drafts.FindAsync(actor.TenantId, id, ct);
        if (lines.Count == 0 && known is null)
        {
            return false;
        }

        if (known is null && (await drafts.ListAsync(actor.TenantId, ct)).Count >= MaxDrafts)
        {
            throw new PortalCatalogException($"You already have {MaxDrafts} unfinished deliveries. Finish or throw away some first.");
        }

        content = new PortalDraftContent(Cut(content.Store), Cut(content.Supplier), Cut(content.Reference), Cut(content.Notes), Cut(content.Paid),
            Cut(content.PaidAmount), Cut(content.Due), lines, Cut(content.Service, 20));
        if (!await drafts.KeepAsync(actor.TenantId, actor.UserId, new PortalDeliveryDraft(id, page, clock.UtcNow, lines.Count(l => l.Item.Length > 0), content), basis, ct))
        {
            throw new PortalDraftChangedException();
        }

        return true;
    }

    /// <summary>Before it is received: somebody may have added items on another device since this page was opened.</summary>
    public async Task EnsureCurrentAsync(PortalActor actor, Guid id, Guid page, Guid? basis, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await drafts.FindAsync(actor.TenantId, id, ct) is { } kept && kept.Page != page && kept.Page != basis)
        {
            throw new PortalDraftChangedException();
        }
    }

    public Task DropAsync(PortalActor actor, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return drafts.DropAsync(actor.TenantId, id, ct);
    }

    private static string Cut(string? text, int max = MaxText) => text?.Trim() is { } t ? t.Length <= max ? t : t[..max] : string.Empty;
}

public sealed class PortalDraftChangedException()
    : PortalCatalogException("This delivery was changed on another device. Open it again from Receive delivery to see everything on it.");
