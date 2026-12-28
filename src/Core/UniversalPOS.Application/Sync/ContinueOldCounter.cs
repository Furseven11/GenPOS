using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;

namespace UniversalPOS.Application.Sync;

public sealed record OldCounter(Guid DeviceId, string Name, bool Blocked, DateTimeOffset? LastUploadAt, DateTimeOffset? NumbersAt,
    long LastSalesNumber, long ZCounter, decimal GrandTotal, bool AlreadyContinued);

public sealed record CounterContinued(string FromName, long LastSalesNumber, long ZCounter, decimal GrandTotal);

/// <summary>
/// Device side of restore from the cloud (Sprint 10 Step 3c): a new counter of a store continues a broken, lost or retired
/// counter's invoice, void and return series, Z-counter and grand total from the cloud, so numbering never restarts.
/// Only on a counter that has issued nothing yet, by someone allowed to restore backups, and only after the old counter
/// was blocked on the portal. Products, customers and users come with the normal download. Numbers the old counter
/// issued after its last upload can't be known: the e-journal records that the series continues after the last uploaded one.
/// </summary>
public sealed class ContinueOldCounterHandler(
    IAuthorizationService authorization,
    DeviceContextReader deviceContext,
    IDeviceCredentialVault vault,
    ICloudCounterApi cloud,
    IDocumentSeriesRepository series,
    ITerminalTotalsRepository totals,
    ICashRepository cash,
    IEJournal journal,
    IAppSettingsRepository settings,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public async Task<IReadOnlyList<OldCounter>> ListAsync(CancellationToken cancellationToken = default)
    {
        await authorization.EnsureAsync(Domain.Identity.Permissions.BackupRestore, null, cancellationToken);
        await RequireLinkedAsync(cancellationToken);
        var answer = await CallAsync(() => cloud.CountersAsync(cancellationToken));
        return answer.Counters.Select(c => new OldCounter(c.DeviceId, c.DeviceName, c.Status == "Blocked", c.LastUploadAt, c.State?.At,
                Last(c.State, SeriesType.Invoice), Last(c.State, SeriesType.ZReading), c.State?.Totals.GrandTotal ?? 0m, c.ContinuedBy is not null))
            .ToList();
    }

    public async Task<CounterContinued> ContinueAsync(Guid fromDeviceId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Domain.Identity.Permissions.BackupRestore, null, cancellationToken);
        await RequireLinkedAsync(cancellationToken);
        var ctx = await deviceContext.GetRequiredAsync(cancellationToken);
        if (await cash.GetOpenAsync(ctx.DeviceId, cancellationToken) is not null)
        {
            throw new ValidationException("Close the open shift first.");
        }

        if ((await series.ListAsync(ctx.DeviceId, cancellationToken)).Any(s => s.LastNumber > 0)
            || (await totals.GetBalanceAsync(ctx.DeviceId, cancellationToken)) is { EntryCount: > 0 })
        {
            throw new ValidationException("This counter already issued its own numbers, so it can't continue another one.");
        }

        var taken = await CallAsync(() => cloud.ContinueAsync(fromDeviceId, cancellationToken));
        var state = taken.State;
        var now = clock.UtcNow;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            foreach (var (type, last) in TerminalState.Numbers(state))
            {
                var row = await series.GetAsync(ctx.DeviceId, type, ct);
                if (row is null)
                {
                    row = new DocumentSeries(ids.NewId(), ctx.TenantId, ctx.DeviceId, type);
                    series.Add(row);
                }

                row.SkipTo(last);
            }

            var balance = await totals.GetBalanceAsync(ctx.DeviceId, ct);
            if (balance is null)
            {
                balance = new TerminalTotalBalance(ids.NewId(), ctx.TenantId, ctx.DeviceId, now);
                totals.Add(balance);
            }

            var t = state.Totals;
            balance.CarryOver(new TerminalCarryOver(new Money(t.GrandTotal), new Money(t.GrossSales), new Money(t.RegularDiscounts),
                new Money(t.SpecialDiscounts), new Money(t.VatExemptions), new Money(t.VatableSales), new Money(t.Vat), new Money(t.VatExemptSales),
                new Money(t.ZeroRatedSales), new Money(t.Voids), new Money(t.Returns), t.Invoices, t.VoidCount, t.ReturnCount), now);

            var lines = new List<string>
            {
                "CONTINUES ANOTHER TERMINAL",
                $"FROM: {taken.FromDeviceName.ToUpperInvariant()}",
                string.Create(CultureInfo.InvariantCulture, $"NUMBERS AS UPLOADED {state.At:yyyy-MM-dd HH:mm} UTC"),
            };
            lines.AddRange(TerminalState.Numbers(state).Select(n =>
                string.Create(CultureInfo.InvariantCulture, $"{n.Type.ToString().ToUpperInvariant()} CONTINUES AFTER {DocumentSeries.Format(n.Last)}")));
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"GRAND TOTAL CARRIED: {t.GrandTotal:N2}"));
            lines.Add("NUMBERS THE OLD TERMINAL ISSUED AFTER");
            lines.Add("ITS LAST UPLOAD ARE NOT KNOWN HERE.");
            await journal.AppendAsync(new EJournalInput(ctx.TenantId, ctx.BranchId, ctx.DeviceId, actor.UserId, "CONTINUE", ids.NewId(),
                taken.FromDeviceId.ToString(), string.Join('\n', lines)), ct);
            await settings.SetAsync(AppSettingKeys.TerminalContinuedFrom, taken.FromDeviceId.ToString(), ct);
            await auditLog.AppendAsync(new AuditEntry("terminal.continued", "device", ctx.DeviceId, actor.TenantId, actor.BranchId, ctx.DeviceId,
                actor.UserId, NewValues: AuditJson.Of(new { from = taken.FromDeviceId, fromName = taken.FromDeviceName, state.Series, state.Totals.GrandTotal, state.At })), ct);
        }, cancellationToken);

        return new CounterContinued(taken.FromDeviceName, Last(state, SeriesType.Invoice), Last(state, SeriesType.ZReading), state.Totals.GrandTotal);
    }

    private async Task RequireLinkedAsync(CancellationToken ct)
    {
        if (await vault.GetAsync(ct) is null)
        {
            throw new ValidationException("Link this counter to the cloud account first (App settings › Cloud account).");
        }
    }

    private static long Last(TerminalStateDto? state, SeriesType type) =>
        state?.Series.TryGetValue(type.ToString(), out var n) == true ? n : 0;

    private static async Task<T> CallAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (CloudRequestException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }
}
