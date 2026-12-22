using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Compliance;

namespace UniversalPOS.Application.Sync;

/// <summary>
/// Device side of restore from the cloud (Sprint 10 Step 3c): before each upload, queues a snapshot of this terminal's
/// last numbers and accumulated totals when they changed since the last one. A replacement counter continues from it.
/// </summary>
internal static class TerminalState
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<TerminalStateDto?> ReadAsync(IServiceProvider sp, Guid deviceId, CancellationToken ct)
    {
        var series = await sp.GetRequiredService<IDocumentSeriesRepository>().ListAsync(deviceId, ct);
        var balance = await sp.GetRequiredService<ITerminalTotalsRepository>().GetBalanceAsync(deviceId, ct);
        if (series.Count == 0 && balance is null)
        {
            return null;
        }

        var numbers = series.ToDictionary(s => s.Type.ToString(), s => s.LastNumber);
        var totals = balance is null
            ? new TerminalTotalsDto(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)
            : new TerminalTotalsDto(balance.GrandTotal.Amount, balance.GrossSales.Amount, balance.RegularDiscounts.Amount, balance.SpecialDiscounts.Amount,
                balance.VatExemptions.Amount, balance.VatableSales.Amount, balance.Vat.Amount, balance.VatExemptSales.Amount, balance.ZeroRatedSales.Amount,
                balance.Voids.Amount, balance.Returns.Amount, balance.Invoices, balance.VoidCount, balance.ReturnCount);
        return new TerminalStateDto(deviceId, numbers.Values.Sum(), numbers, totals, sp.GetRequiredService<IClock>().UtcNow);
    }

    public static async Task EnqueueIfChangedAsync(IServiceProvider sp, Guid deviceId, CancellationToken ct)
    {
        if (await ReadAsync(sp, deviceId, ct) is not { } state)
        {
            return;
        }

        var signature = JsonSerializer.Serialize(state with { At = default }, Json);
        var settings = sp.GetRequiredService<IAppSettingsRepository>();
        if (await settings.GetAsync(AppSettingKeys.SyncTerminalStateSent, ct) == signature)
        {
            return;
        }

        await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async c =>
        {
            await sp.GetRequiredService<IOutboxWriter>().EnqueueAsync(SyncEventTypes.TerminalState, "terminal", deviceId, state, c);
            await settings.SetAsync(AppSettingKeys.SyncTerminalStateSent, signature, c);
        }, ct);
    }

    /// <summary>The series a replacement continues; numbers it doesn't know (from a newer app) are ignored.</summary>
    public static IEnumerable<(SeriesType Type, long Last)> Numbers(TerminalStateDto state) =>
        state.Series.Select(kv => (Ok: Enum.TryParse<SeriesType>(kv.Key, out var t) && Enum.IsDefined(t), t, kv.Value))
            .Where(x => x.Ok && x.Value > 0).Select(x => (x.t, x.Value));
}
