using System.Text.Json;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Sync;

/// <param name="CanChange">False: this device is not linked, so there are no other tills to check with.</param>
public sealed record LastPieceSettings(LastPieceRules Rules, bool CanChange);

public sealed record SaveLastPieceCommand(bool Enabled, decimal AlmostOut, bool OfflineNeedsManager, Guid? ApprovalId = null);

/// <summary>
/// The store's last-piece check (docs/SPRINT-21.md). The server keeps it, so it is changed online; every till remembers what the server
/// last said.
/// </summary>
public sealed class LastPieceSettingsHandler(
    IAuthorizationService authorization,
    IAppSettingsRepository settings,
    IDeviceCredentialVault vault,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    ILastPieceDecider? decider = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string Write(LastPieceRules rules) => JsonSerializer.Serialize(rules, Json);

    internal static async Task<LastPieceRules> ReadAsync(IAppSettingsRepository settings, CancellationToken ct) =>
        await settings.GetAsync(AppSettingKeys.StockRules, ct) is { Length: > 0 } json ? JsonSerializer.Deserialize<LastPieceRules>(json, Json) ?? LastPieceRules.Off
            : LastPieceRules.Off;

    public async Task<LastPieceSettings> GetAsync(CancellationToken cancellationToken = default)
    {
        authorization.RequireSignedIn();
        return new LastPieceSettings(await ReadAsync(settings, cancellationToken), decider is not null && await vault.GetAsync(cancellationToken) is not null);
    }

    public async Task SaveAsync(SaveLastPieceCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SettingsEdit, command.ApprovalId, cancellationToken);
        if (command.AlmostOut is <= 0 or > LastPieceRules.MaxAlmostOut)
        {
            throw new ValidationException($"Enter a number of pieces from 1 to {LastPieceRules.MaxAlmostOut:N0}.");
        }

        if (decider is null || await vault.GetAsync(cancellationToken) is null)
        {
            throw new ValidationException("Link this device to your cloud account first. The check works between the counters of a branch.");
        }

        var before = await ReadAsync(settings, cancellationToken);
        LastPieceRules saved;
        try
        {
            saved = await decider.SetRulesAsync(new SetLastPieceRulesRequest(command.Enabled, command.AlmostOut, command.OfflineNeedsManager, actor.UserId), cancellationToken);
        }
        catch (CloudRequestException ex) when (ex.StatusCode == 404)
        {
            throw new ValidationException("The server does not have this check yet. Update the server first.", ex);
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await settings.SetAsync(AppSettingKeys.StockRules, Write(saved), ct);
            await auditLog.AppendAsync(new AuditEntry("settings.last_piece_updated", "branch", actor.BranchId, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, AuditJson.Of(before), AuditJson.Of(new { values = saved, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }
}
