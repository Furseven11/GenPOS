using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Application.Cash;

/// <summary>One payment method's part of a document's effect on the drawer (signed: in positive, out negative).</summary>
internal sealed record DrawerLine(string Code, string Name, bool IsCash, decimal Amount);

/// <summary>
/// Ties money documents (sales, voids, returns, utang payments and their voids) to the terminal's open shift. Handlers
/// call <see cref="ShiftAsync"/> before their unit of work (it refuses when a shift is required and none is open) and
/// <see cref="Record"/> inside it, so the document and its drawer movements are saved together.
/// </summary>
public sealed class CashDrawer(ICashRepository cash, ICashSettingsRepository settings, CashSupport support, IIdGenerator ids)
{
    internal async Task<CashSession?> ShiftAsync(Actor actor, CancellationToken ct)
    {
        var s = await settings.GetAsync(actor.TenantId, ct);
        var open = await cash.GetOpenAsync(actor.DeviceId, ct);
        if (open is null)
        {
            await support.EnsureDayOpenAsync(actor, null, ct);
            return s.ShiftRequired ? throw new ValidationException("Open a shift first, with the starting cash in the drawer.") : null;
        }

        if (!s.SharedDrawer && open.OpenedBy != actor.UserId)
        {
            throw new ValidationException("Another cashier's shift is open on this counter. Close it first, then open your own.");
        }

        await support.EnsureDayOpenAsync(actor, open, ct);
        return open;
    }

    internal void Record(Actor actor, CashSession? shift, CashMovementKind kind, Guid documentId, string documentNumber,
        IEnumerable<DrawerLine> lines, DateTimeOffset now, string? note = null)
    {
        if (shift is null)
        {
            return;
        }

        var list = lines.ToList();
        if (list.Count == 0)
        {
            list.Add(new DrawerLine("CASH", "Cash", true, 0m));
        }

        foreach (var l in list)
        {
            cash.Add(Rule(() => new CashMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, shift.Id, actor.UserId, kind, documentId,
                documentNumber, l.Code, l.Name, l.IsCash, new Money(l.Amount), now, note: note)));
        }
    }

    /// <summary>A cash tip taken with a sale (Sprint 08e Step 3): a cash-in line with reason Tip, so the count still balances.</summary>
    internal void RecordTip(Actor actor, CashSession? shift, Guid saleId, string documentNumber, decimal amount, DateTimeOffset now)
    {
        if (shift is null || amount <= 0)
        {
            return;
        }

        cash.Add(Rule(() => new CashMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, shift.Id, actor.UserId, CashMovementKind.CashIn,
            saleId, documentNumber, "CASH", "Cash", true, new Money(amount), now, CashReason.Tip, "Tip")));
    }

    private static T Rule<T>(Func<T> change)
    {
        try
        {
            return change();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }
}
