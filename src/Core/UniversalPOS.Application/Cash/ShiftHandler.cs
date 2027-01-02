using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Cash;

public static class CashEvents
{
    public const string ShiftOpened = "cash.shift.opened";
    public const string ShiftClosed = "cash.shift.closed";
    public const string Movement = "cash.movement.recorded";
    public const string ZReading = "readings.z.taken";
    public const string SettingsUpdated = "cash.settings.updated";
}

/// <summary>
/// The terminal's shift: open with a starting fund, cash in, cash out, no-sale drawer opens, an X-reading at any time,
/// and the close with a cash count (blind by default), over/short with a reason, and the stored X-reading.
/// </summary>
public sealed class ShiftHandler(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    ICashRepository cash,
    ICashSettingsRepository cashSettings,
    IReadingRepository readings,
    ISaleRepository sales,
    CashSupport support,
    ComplianceService compliance,
    ReadingBreakdownBuilder breakdown,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ShiftStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var settings = await cashSettings.GetAsync(actor.TenantId, cancellationToken);
        var open = await cash.GetOpenAsync(actor.DeviceId, cancellationToken);
        var missed = await support.MissedZAsync(actor, cancellationToken);
        return new ShiftStatus(open is null ? null : await ViewAsync(actor, open, cancellationToken), settings, missed);
    }

    private async Task<ShiftView> ViewAsync(Actor actor, CashSession s, CancellationToken ct)
    {
        var zone = await support.ZoneAsync(actor, ct);
        var moves = await cash.ListMovementsAsync([s.Id], ct);
        var names = await support.NamesAsync(moves.Select(m => m.UserId).Append(s.OpenedBy), ct);
        var saleMoves = moves.Where(m => m.Kind == CashMovementKind.Sale).ToList();
        return new ShiftView(s.Id, s.Number, names[s.OpenedBy], StoreTime.ToLocal(s.OpenedAt, zone), s.StartingFund.Amount,
            CashSession.Expected(s.StartingFund, moves).Amount, saleMoves.Select(m => m.DocumentId).Distinct().Count(),
            saleMoves.Sum(m => m.Amount.Amount),
            moves.Where(m => m.Kind is CashMovementKind.CashIn or CashMovementKind.CashOut or CashMovementKind.NoSale
                    or CashMovementKind.ServiceIn or CashMovementKind.ServiceOut)
                .Select(m => new ShiftMovementRow(StoreTime.ToLocal(m.OccurredAt, zone), m.DocumentNumber,
                    m.Kind switch
                    {
                        CashMovementKind.CashIn => "Cash in",
                        CashMovementKind.CashOut => "Cash out",
                        CashMovementKind.ServiceIn => "Service in",
                        CashMovementKind.ServiceOut => "Service out",
                        _ => "Drawer opened",
                    },
                    m.Kind is CashMovementKind.ServiceIn or CashMovementKind.ServiceOut ? m.Note ?? "Service" : ReadingCalculator.ReasonText(m.Reason),
                    m.Amount.Amount, m.Note, names[m.UserId]))
                .ToList(),
            s.OpenedBy == actor.UserId);
    }

    public async Task<ShiftView> OpenAsync(OpenShiftCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CashShift, command.ApprovalId, cancellationToken);
        if (await cash.GetOpenAsync(actor.DeviceId, cancellationToken) is not null)
        {
            throw new ValidationException("A shift is already open on this counter.");
        }

        await support.EnsureDayOpenAsync(actor, null, cancellationToken);

        var now = clock.UtcNow;
        CashSession? shift = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = long.Parse(await compliance.NextNumberAsync(actor, SeriesType.Shift, ct), CultureInfo.InvariantCulture);
            shift = Rule(() => new CashSession(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, number, actor.UserId,
                new Money(command.StartingFund), now));
            cash.Add(shift);
            await outbox.EnqueueAsync(CashEvents.ShiftOpened, "cash_session", shift.Id,
                new { shift.Id, actor.TenantId, actor.BranchId, actor.DeviceId, shift.Number, StartingFund = shift.StartingFund.Amount, now }, ct);
            await auditLog.AppendAsync(new AuditEntry("cash.shift_opened", "cash_session", shift.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { shift.Number, startingFund = shift.StartingFund.Amount, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return await ViewAsync(actor, shift!, cancellationToken);
    }

    /// <summary>Cash in (change fund) or cash out (pickup, expense, other). Returns the slip, already in the e-journal.</summary>
    public async Task<CashSlipResult> CashMoveAsync(CashMoveCommand command, PaperWidth width, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(command.In ? Permissions.CashIn : Permissions.CashOut, command.ApprovalId, cancellationToken);
        if (command.Amount <= 0)
        {
            throw new ValidationException("Enter an amount above zero.");
        }

        var shift = await RequireOpenAsync(actor, cancellationToken);
        if (!command.In)
        {
            var expected = CashSession.Expected(shift.StartingFund, await cash.ListMovementsAsync([shift.Id], cancellationToken));
            if (new Money(command.Amount) > expected)
            {
                throw new ValidationException($"The drawer should only have {expected.Amount:N2} in cash.");
            }
        }

        return await SlipAsync(actor, shift, command.In ? CashMovementKind.CashIn : CashMovementKind.CashOut, command.Reason,
            command.In ? command.Amount : -command.Amount, command.Note, width, cancellationToken);
    }

    /// <summary>Opens the drawer without a sale (manager approval by default); no money moves, the open is recorded.</summary>
    public async Task<CashSlipResult> NoSaleAsync(NoSaleCommand command, PaperWidth width, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CashNoSale, command.ApprovalId, cancellationToken);
        var shift = await RequireOpenAsync(actor, cancellationToken);
        return await SlipAsync(actor, shift, CashMovementKind.NoSale, null, 0, command.Reason, width, cancellationToken);
    }

    private async Task<CashSlipResult> SlipAsync(Actor actor, CashSession shift, CashMovementKind kind, CashReason? reason, decimal amount, string? note,
        PaperWidth width, CancellationToken cancellationToken)
    {
        CashSlipResult? result = null;
        await unitOfWork.ExecuteAsync(async ct => result = (await WriteSlipAsync(actor, shift, kind, reason, amount, note, width, ct)).Result,
            cancellationToken);
        return result!;
    }

    /// <summary>
    /// Records a cash in, cash out or no-sale with its slip, e-journal entry, outbox event and audit entry. Call inside the
    /// caller's unit of work (supplier payments and expenses paid from the drawer use it too).
    /// </summary>
    internal async Task<(CashSlipResult Result, CashMovement Movement)> WriteSlipAsync(Actor actor, CashSession shift, CashMovementKind kind,
        CashReason? reason, decimal amount, string? note, PaperWidth width, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var header = await support.HeaderAsync(actor, now, ct);
        var zone = await support.ZoneAsync(actor, ct);
        var userName = await support.NameAsync(actor.UserId, ct);
        var approver = actor.ApprovedBy is null ? null : await support.NameAsync(actor.ApprovedBy, ct);
        var (title, type) = kind switch
        {
            CashMovementKind.CashIn => ("CASH IN", DocumentTypes.CashIn),
            CashMovementKind.CashOut => ("CASH OUT", DocumentTypes.CashOut),
            _ => ("NO SALE", DocumentTypes.NoSale),
        };
        var number = "CS-" + await compliance.NextNumberAsync(actor, SeriesType.CashSlip, ct);
        var movement = Rule(() => new CashMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, shift.Id, actor.UserId, kind,
            ids.NewId(), number, "CASH", "Cash", true, new Money(amount), now, reason, note, actor.ApprovedBy));
        cash.Add(movement);
        var data = new CashSlipData(header, title, number, shift.Number,
            kind == CashMovementKind.NoSale ? "Drawer opened" : ReadingCalculator.ReasonText(reason), amount, movement.Note, userName, approver,
            StoreTime.ToLocal(now, zone));
        var slip = ReceiptBuilder.BuildCashSlip(data, width);
        await compliance.JournalAsync(actor, type, movement.DocumentId, number, ReceiptBuilder.BuildCashSlip(data, PaperWidth.Mm80), ct);
        await outbox.EnqueueAsync(CashEvents.Movement, "cash_movement", movement.Id,
            new { movement.Id, movement.SessionId, Kind = kind.ToString(), Reason = reason?.ToString(), amount, movement.Note, number, now }, ct);
        await auditLog.AppendAsync(new AuditEntry("cash." + kind.ToString().ToLowerInvariant(), "cash_movement", movement.Id, actor.TenantId,
            actor.BranchId, actor.DeviceId, actor.UserId, null,
            AuditJson.Of(new { number, shift = shift.Number, reason = reason?.ToString(), amount, movement.Note, approvedBy = actor.ApprovedBy })), ct);
        return (new CashSlipResult(number, slip), movement);
    }

    /// <summary>The open shift for a cash out of <paramref name="amount"/>; refuses when there is none or the drawer lacks the cash.</summary>
    internal async Task<CashSession> ShiftForCashOutAsync(Actor actor, decimal amount, CancellationToken ct)
    {
        var shift = await RequireOpenAsync(actor, ct);
        var expected = CashSession.Expected(shift.StartingFund, await cash.ListMovementsAsync([shift.Id], ct));
        if (new Money(amount) > expected)
        {
            throw new ValidationException($"The drawer should only have {expected.Amount:N2} in cash.");
        }

        return shift;
    }

    /// <summary>Expected cash and over/short for a count, before closing (shown after the blind count).</summary>
    public async Task<ClosePreview> PreviewCloseAsync(CountInput count, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(count);
        var actor = authorization.RequireSignedIn();
        var shift = await RequireOpenAsync(actor, cancellationToken);
        var settings = await cashSettings.GetAsync(actor.TenantId, cancellationToken);
        var expected = CashSession.Expected(shift.StartingFund, await cash.ListMovementsAsync([shift.Id], cancellationToken)).Amount;
        var counted = count.Counted;
        var overShort = counted - expected;
        return new ClosePreview(expected, counted, overShort, overShort != 0, Math.Abs(overShort) > settings.VarianceThreshold);
    }

    public async Task<CloseShiftResult> CloseAsync(CloseShiftCommand command, PaperWidth width, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var signedIn = authorization.RequireSignedIn();
        var shift = await RequireOpenAsync(signedIn, cancellationToken);
        var settings = await cashSettings.GetAsync(signedIn.TenantId, cancellationToken);
        var movements = await cash.ListMovementsAsync([shift.Id], cancellationToken);
        var expected = CashSession.Expected(shift.StartingFund, movements);
        var counted = new Money(command.Count.Counted);
        var needed = new List<string>();
        if (Math.Abs((counted - expected).Amount) > settings.VarianceThreshold)
        {
            needed.Add(Permissions.CashVarianceOverLimit);
        }

        if (shift.OpenedBy != signedIn.UserId)
        {
            needed.Add(Permissions.CashCloseOther);
        }

        needed.Add(Permissions.CashShift);
        var actor = await EnsureAllAsync(signedIn, needed, command.ApprovalId, cancellationToken);
        var now = clock.UtcNow;
        var zone = await support.ZoneAsync(actor, cancellationToken);
        var header = await support.HeaderAsync(actor, now, cancellationToken);
        var shiftSales = await sales.ListByIdsAsync(movements.Where(m => m.Kind == CashMovementKind.Sale).Select(m => m.DocumentId).Distinct().ToList(),
            cancellationToken);
        var names = await support.NamesAsync(shiftSales.Select(s => s.UserId).Append(actor.UserId), cancellationToken);
        var approver = actor.ApprovedBy is null ? null : await support.NameAsync(actor.ApprovedBy, cancellationToken);
        var number = "X-" + DocumentSeries.Format(shift.Number);
        var bir = await breakdown.ForMovementsAsync(actor.TenantId, movements, shiftSales, cancellationToken);
        ReadingTotals? totals = null;
        Reading? reading = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            Rule(() => shift.Close(expected, counted, command.Count.Lines, command.Reason, actor.UserId, actor.ApprovedBy, now));
            totals = ReadingCalculator.Shift(shift, movements, shiftSales, names, number, StoreTime.Day(shift.OpenedAt, zone),
                StoreTime.ToLocal(shift.OpenedAt, zone), StoreTime.ToLocal(now, zone), names[actor.UserId], approver, soFar: false) with { Bir = bir };
            var t = totals;
            reading = Rule(() => new Reading(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, ReadingType.X, number, null, shift.Id,
                t.BusinessDate, shift.OpenedAt, now, 0, 0, Money.Zero, Money.Zero, new Money(t.Gross), new Money(t.Net),
                JsonSerializer.Serialize(t, Json), ReceiptBuilder.JournalText(ReceiptBuilder.BuildReading(header, t, PaperWidth.Mm80)), actor.UserId,
                actor.ApprovedBy, now));
            readings.Add(reading);
            await compliance.JournalAsync(actor, DocumentTypes.XReading, reading.Id, number, ReceiptBuilder.BuildReading(header, t, PaperWidth.Mm80), ct);
            await outbox.EnqueueAsync(CashEvents.ShiftClosed, "cash_session", shift.Id,
                new
                {
                    shift.Id, shift.Number, Expected = expected.Amount, Counted = counted.Amount, OverShort = shift.OverShort.Amount, shift.OverShortReason,
                    ReadingId = reading.Id, now,
                }, ct);
            await auditLog.AppendAsync(new AuditEntry("cash.shift_closed", "cash_session", shift.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null,
                AuditJson.Of(new
                {
                    shift.Number, expected = expected.Amount, counted = counted.Amount, overShort = shift.OverShort.Amount, reason = shift.OverShortReason,
                    approvedBy = actor.ApprovedBy,
                })), ct);
        }, cancellationToken);
        return new CloseShiftResult(reading!.Id, shift.Number, expected.Amount, counted.Amount, shift.OverShort.Amount,
            ReceiptBuilder.BuildReading(header, totals!, width));
    }

    /// <summary>"Shift so far" X-reading without closing; printed any number of times and kept in the e-journal.</summary>
    public async Task<ReceiptDocument> XReadingAsync(PaperWidth width, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.ReadingsX, approvalId, cancellationToken);
        var shift = await RequireOpenAsync(actor, cancellationToken);
        var now = clock.UtcNow;
        var zone = await support.ZoneAsync(actor, cancellationToken);
        var header = await support.HeaderAsync(actor, now, cancellationToken);
        var movements = await cash.ListMovementsAsync([shift.Id], cancellationToken);
        var shiftSales = await sales.ListByIdsAsync(movements.Where(m => m.Kind == CashMovementKind.Sale).Select(m => m.DocumentId).Distinct().ToList(),
            cancellationToken);
        var names = await support.NamesAsync(shiftSales.Select(s => s.UserId).Append(actor.UserId), cancellationToken);
        var number = "X-" + DocumentSeries.Format(shift.Number);
        var totals = ReadingCalculator.Shift(shift, movements, shiftSales, names, number, StoreTime.Day(shift.OpenedAt, zone),
            StoreTime.ToLocal(shift.OpenedAt, zone), StoreTime.ToLocal(now, zone), names[actor.UserId], null, soFar: true) with
        {
            Bir = await breakdown.ForMovementsAsync(actor.TenantId, movements, shiftSales, cancellationToken),
        };
        await unitOfWork.ExecuteAsync(ct => compliance.JournalAsync(actor, DocumentTypes.XReading, shift.Id, number,
            ReceiptBuilder.BuildReading(header, totals, PaperWidth.Mm80), ct), cancellationToken);
        return ReceiptBuilder.BuildReading(header, totals, width);
    }

    public async Task<CashSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return await cashSettings.GetAsync(actor.TenantId, cancellationToken);
    }

    public async Task SaveSettingsAsync(SaveCashSettingsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SettingsEdit, command.ApprovalId, cancellationToken);
        Rule(() =>
        {
            command.Settings.Validate();
            return true;
        });
        var before = await cashSettings.GetAsync(actor.TenantId, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await cashSettings.SaveAsync(actor.TenantId, command.Settings, actor.UserId, ct);
            await outbox.EnqueueAsync(CashEvents.SettingsUpdated, "cash_settings", actor.TenantId, new { actor.TenantId, command.Settings }, ct);
            await auditLog.AppendAsync(new AuditEntry("settings.cash_updated", "cash_settings", actor.TenantId, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, AuditJson.Of(before), AuditJson.Of(new { values = command.Settings, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    private async Task<CashSession> RequireOpenAsync(Actor actor, CancellationToken ct) =>
        await cash.GetOpenAsync(actor.DeviceId, ct) ?? throw new ValidationException("No shift is open on this counter.");

    /// <summary>One approval for the strongest missing right; the approving manager must also hold the others.</summary>
    private async Task<Actor> EnsureAllAsync(Actor actor, IReadOnlyList<string> needed, Guid? approvalId, CancellationToken ct)
    {
        var mine = await permissionResolver.ResolveAsync(actor.UserId, actor.BranchId, ct);
        var missing = needed.Where(p => !mine.Has(p)).ToList();
        if (missing.Count == 0)
        {
            return await authorization.EnsureAsync(needed[^1], null, ct);
        }

        var approved = await authorization.EnsureAsync(missing[0], approvalId, ct);
        if (approved.ApprovedBy is { } approver && missing.Count > 1)
        {
            var theirs = await permissionResolver.ResolveAsync(approver, actor.BranchId, ct);
            var lacking = missing.Skip(1).FirstOrDefault(p => !theirs.Has(p));
            if (lacking is not null)
            {
                throw new ForbiddenException(lacking, "The approving manager may not close this shift.");
            }
        }

        return approved;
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

    private static void Rule(Action change) => Rule(() =>
    {
        change();
        return true;
    });
}
