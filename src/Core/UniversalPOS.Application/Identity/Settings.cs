using System.Globalization;
using System.Text;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Identity;

public sealed record UpdateSecuritySettingsCommand(
    int MaxFailedAttempts,
    int AutoLockMinutes,
    int MinPinLength,
    int ApprovalValidSeconds,
    int RevokedGraceHours,
    SignInStyle SignInStyle,
    Guid? ApprovalId = null);

public sealed class SecuritySettingsHandler(
    IAuthorizationService authorization,
    DeviceContextReader deviceContext,
    ISecuritySettingsRepository settings,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog)
{
    /// <summary>Needs no session: the sign-in screen and auto-lock read it.</summary>
    public async Task<SecuritySettings> GetAsync(CancellationToken cancellationToken = default)
    {
        var context = await deviceContext.GetAsync(cancellationToken);
        return context is null ? SecuritySettings.Default : await settings.GetAsync(context.TenantId, cancellationToken);
    }

    public async Task UpdateAsync(UpdateSecuritySettingsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SettingsEdit, command.ApprovalId, cancellationToken);
        var before = await settings.GetAsync(actor.TenantId, cancellationToken);

        SecuritySettings updated;
        try
        {
            updated = new SecuritySettings(command.MaxFailedAttempts, command.AutoLockMinutes, command.MinPinLength,
                command.ApprovalValidSeconds, command.RevokedGraceHours, command.SignInStyle);
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await settings.SaveAsync(actor.TenantId, updated, actor.UserId, ct);
            await outbox.EnqueueAsync(SyncEventTypes.SecuritySettingsUpdated, "security_settings", actor.TenantId,
                new { actor.TenantId, Settings = updated }, ct);
            await auditLog.AppendAsync(new AuditEntry("settings.security_updated", "security_settings", actor.TenantId,
                actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, AuditJson.Of(before),
                AuditJson.Of(new { values = updated, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }
}

/// <summary>One line of the activity log as shown and exported: who did what, with the values before and after.</summary>
public sealed record AuditTrailRow(long Sequence, DateTimeOffset LocalTime, string UserName, string Action, string EntityType, string? OldValues,
    string? NewValues);

/// <summary>The activity log (audit trail): list, TXT or CSV export, and a print for the receipt printer. Needs audit.view.</summary>
public sealed class AuditLogViewer(
    IAuthorizationService authorization,
    IAuditLogQueries queries,
    IUserRepository users,
    IBranchRepository branches,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog)
{
    public const int MaxExportRows = 100_000;
    public const int MaxPrintRows = 300;

    public async Task<IReadOnlyList<AuditLogItem>> ListAsync(AuditLogQuery query, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(Permissions.AuditView, approvalId, cancellationToken);
        return await queries.ListAsync(query with { Take = Math.Clamp(query.Take, 1, 1000) }, cancellationToken);
    }

    /// <summary>Newest first, with user names.</summary>
    /// <param name="from">First store-local day.</param>
    /// <param name="to">Last store-local day (inclusive).</param>
    public async Task<IReadOnlyList<AuditTrailRow>> RowsAsync(DateOnly from, DateOnly to, string? actionPrefix = null, int take = 500,
        Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.AuditView, approvalId, cancellationToken);
        return await ReadAsync(actor, from, to, actionPrefix, Math.Clamp(take, 1, 1000), cancellationToken);
    }

    /// <summary>The whole period, oldest first. The export itself is written to the log.</summary>
    public async Task<ExportFile> ExportAsync(DateOnly from, DateOnly to, ExportFormat format, string? actionPrefix = null, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.AuditView, approvalId, cancellationToken);
        var rows = await ReadAsync(actor, from, to, actionPrefix, MaxExportRows, cancellationToken);
        var sb = new StringBuilder();
        if (format == ExportFormat.Csv)
        {
            Csv.AppendRecord(sb, ["sequence", "date_time", "user", "activity", "record", "values_before", "values_after"]);
            foreach (var r in rows.Reverse())
            {
                Csv.AppendRecord(sb, [Number(r), Stamp(r), Csv.ProtectText(r.UserName), r.Action, r.EntityType, Csv.ProtectText(r.OldValues),
                    Csv.ProtectText(r.NewValues)]);
            }
        }
        else
        {
            sb.Append(CultureInfo.InvariantCulture, $"ACTIVITY LOG {from:yyyy-MM-dd} to {to:yyyy-MM-dd}\r\n\r\n");
            foreach (var r in rows.Reverse())
            {
                sb.Append(CultureInfo.InvariantCulture, $"#{Number(r)} {Stamp(r)} {r.UserName}: {r.Action} ({r.EntityType})\r\n");
                if (r.OldValues is not null)
                {
                    sb.Append("  before: ").Append(r.OldValues).Append("\r\n");
                }

                if (r.NewValues is not null)
                {
                    sb.Append("  after:  ").Append(r.NewValues).Append("\r\n");
                }
            }
        }

        await WriteAsync(actor, "audit.exported", from, to, rows.Count, format.ToString(), cancellationToken);
        return new ExportFile($"activity-log_{from:yyyyMMdd}-{to:yyyyMMdd}.{(format == ExportFormat.Csv ? "csv" : "txt")}", sb.ToString(), rows.Count);
    }

    /// <summary>The newest lines of the period for the receipt printer (a long period is for the export).</summary>
    public async Task<ReceiptDocument> PrintAsync(DateOnly from, DateOnly to, PaperWidth width, string? actionPrefix = null, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.AuditView, approvalId, cancellationToken);
        var rows = await ReadAsync(actor, from, to, actionPrefix, MaxPrintRows, cancellationToken);
        var lines = new List<ReceiptLine>
        {
            new ReceiptTextLine("ACTIVITY LOG", ReceiptAlignment.Center, Bold: true),
            new ReceiptTextLine($"{from:yyyy-MM-dd} to {to:yyyy-MM-dd}", ReceiptAlignment.Center),
            new ReceiptSeparatorLine(),
        };
        foreach (var r in rows)
        {
            lines.Add(new ReceiptTextLine($"{Stamp(r)} {r.UserName}"));
            lines.Add(new ReceiptTextLine($"  {r.Action}", Bold: true));
            if (r.OldValues is not null)
            {
                lines.Add(new ReceiptTextLine("  before: " + r.OldValues));
            }

            if (r.NewValues is not null)
            {
                lines.Add(new ReceiptTextLine("  after: " + r.NewValues));
            }
        }

        if (rows.Count == MaxPrintRows)
        {
            lines.Add(new ReceiptTextLine($"Newest {MaxPrintRows} lines only. Export the file for all."));
        }

        lines.Add(new ReceiptFeedLine(3));
        await WriteAsync(actor, "audit.printed", from, to, rows.Count, null, cancellationToken);
        return new ReceiptDocument(width, lines);
    }

    private async Task<IReadOnlyList<AuditTrailRow>> ReadAsync(Actor actor, DateOnly from, DateOnly to, string? prefix, int take, CancellationToken ct)
    {
        if (to < from || to.DayNumber - from.DayNumber > 366)
        {
            throw new ValidationException("Choose a period of at most one year.");
        }

        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, ct))?.TimeZone);
        var items = await queries.ListAsync(new AuditLogQuery(StoreTime.Bounds(from, zone).From, StoreTime.Bounds(to, zone).To.AddTicks(-1), null,
            string.IsNullOrWhiteSpace(prefix) ? null : prefix.Trim(), take), ct);
        var names = (await users.ListAsync(actor.TenantId, ct)).ToDictionary(u => u.Id, u => u.DisplayName);
        return items.Select(i => new AuditTrailRow(i.Sequence, StoreTime.ToLocal(i.OccurredAt, zone),
            i.UserId is { } id ? names.GetValueOrDefault(id, "?") : "System", i.Action, i.EntityType, i.OldValues, i.NewValues)).ToList();
    }

    private Task WriteAsync(Actor actor, string action, DateOnly from, DateOnly to, int rows, string? format, CancellationToken ct) =>
        unitOfWork.ExecuteAsync(c => auditLog.AppendAsync(new AuditEntry(action, "audit_log", actor.DeviceId, actor.TenantId, actor.BranchId,
            actor.DeviceId, actor.UserId, null, AuditJson.Of(new { from, to, rows, format, approvedBy = actor.ApprovedBy })), c), ct);

    private static string Number(AuditTrailRow r) => r.Sequence.ToString(CultureInfo.InvariantCulture);

    private static string Stamp(AuditTrailRow r) => r.LocalTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
