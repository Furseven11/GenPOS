using System.Text.Json;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Identity;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.Devices;

/// <summary>A counter's settings as they travel between it and the portal.</summary>
/// <param name="Id">The counter.</param>
/// <param name="CounterVersion">The counter's last upload that is in them, so the counter knows whether an upload of its own arrived before the owner saved.</param>
/// <param name="PortalAt">When the owner saved them on the portal; null = as the counter sent them.</param>
public sealed record CounterSettingsPayload(Guid Id, Guid TenantId, CounterSettings Settings, long RowVersion, long CounterVersion, DateTimeOffset? PortalAt = null);

/// <summary>
/// The settings of this counter and the owner's portal, two-way (docs/SPRINT-40.md). Every counter has one master record, whose id is the counter's. The
/// counter sends its settings when they changed, wherever that was done, and takes over what the owner saved on the portal. The server wins.
/// </summary>
public sealed class CounterSettingsSync(
    DeviceContextReader deviceContext,
    ISecuritySettingsRepository security,
    ICashSettingsRepository cash,
    ISalesSettingsRepository sales,
    IFoodSettingsRepository food,
    IBusinessSettingsStore business,
    IAppSettingsRepository appSettings,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    ICounterHardwareSettings? hardware = null)
{
    /// <summary>The kind of the master record.</summary>
    public const string Kind = "counter_settings";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Uploads kept to compare with; the server answers long before there are more.</summary>
    private const int MaxSent = 10;

    private sealed record Snapshot(long Version, CounterSettings Settings);

    /// <param name="Received">The last that came from the portal.</param>
    /// <param name="Sent">What this counter sent after that. An upload may still wait, or lose against the owner's change.</param>
    /// <param name="Next">The version of the next upload.</param>
    private sealed record Shared(Guid DeviceId, Snapshot? Received, IReadOnlyList<Snapshot> Sent, long Next)
    {
        public Snapshot? Last => Sent.Count > 0 ? Sent[^1] : Received;

        /// <summary>What the owner had on the screen when they saved: without an upload that came too late.</summary>
        public CounterSettings? Known(long counterVersion) => (Sent.LastOrDefault(s => s.Version <= counterVersion) ?? Received)?.Settings;

        public Shared Send(Snapshot upload) => this with { Sent = [.. Sent.TakeLast(MaxSent - 1), upload], Next = upload.Version + 1 };

        /// <summary>
        /// An upload that is not in what came, though its version is not newer, has lost. The server then lifts, or will lift, its version above that upload's;
        /// the next upload has to be above that again, else it loses too and the two chase each other.
        /// </summary>
        public Shared Receive(Snapshot came, long counterVersion) => Sent.Any(s => s.Version > counterVersion && s.Version <= came.Version)
            ? this with { Received = came, Sent = [], Next = Math.Max(came.Version, Sent[^1].Version + 1) + 1 }
            : this with { Received = came, Sent = Sent.Where(s => s.Version > came.Version).ToList(), Next = Math.Max(Next, came.Version + 1) };
    }

    /// <summary>The record in a payload, or null when it can't be read.</summary>
    internal static CounterSettingsPayload? Read(JsonElement payload)
    {
        try
        {
            return payload.ValueKind == JsonValueKind.Object && payload.Deserialize<CounterSettingsPayload>(Json) is { Settings: not null } read ? read : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Before each upload: sends the settings when they are not what the server has. The first time that is always so.</summary>
    public async Task EnqueueIfChangedAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        if (await deviceContext.GetAsync(cancellationToken) is not { } context || context.DeviceId != deviceId)
        {
            return;
        }

        var shared = await SharedAsync(deviceId, cancellationToken);
        var now = await CurrentAsync(context.TenantId, cancellationToken);
        if (now == shared?.Last?.Settings)
        {
            return;
        }

        shared ??= new Shared(deviceId, null, [], 1);
        var version = shared.Next;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await outbox.EnqueueAsync(SyncEventTypes.CounterSettings, Kind, deviceId, new CounterSettingsPayload(deviceId, context.TenantId, now, version, version), ct);
            await KeepAsync(shared.Send(new Snapshot(version, now)), ct);
        }, cancellationToken);
    }

    /// <summary>Takes over what came down, inside the caller's transaction. Another counter's settings are left alone. Returns why it has to wait, or null.</summary>
    internal async Task<string?> ApplyAsync(Guid tenantId, SyncChangeDto change, CancellationToken ct)
    {
        if (await deviceContext.GetAsync(ct) is not { } context || context.DeviceId != change.Id)
        {
            return null;
        }

        var shared = await SharedAsync(change.Id, ct);
        if (shared?.Received?.Version >= change.RowVersion)
        {
            return null;
        }

        if (Read(change.Payload) is not { } read)
        {
            return "The settings from the portal can't be read by this version of the app. Update the app.";
        }

        var before = await CurrentAsync(tenantId, ct);
        var after = before.Take(read.Settings, shared?.Known(read.CounterVersion));
        await SaveAsync(tenantId, before, after, ct);
        await KeepAsync((shared ?? new Shared(change.Id, null, [], 1)).Receive(new Snapshot(change.RowVersion, read.Settings), read.CounterVersion), ct);
        if (before != after)
        {
            await auditLog.AppendAsync(new AuditEntry("settings.counter_updated", Kind, change.Id, tenantId, context.BranchId, change.Id,
                OldValues: AuditJson.Of(before), NewValues: AuditJson.Of(new { from = "portal", values = after })), ct);
        }

        return null;
    }

    private async Task<CounterSettings> CurrentAsync(Guid tenantId, CancellationToken ct)
    {
        var s = await security.GetAsync(tenantId, ct);
        var c = await cash.GetAsync(tenantId, ct);
        var sell = await sales.GetAsync(tenantId, ct);
        var f = await food.GetAsync(tenantId, ct);
        var fast = await business.GetAsync<FastFoodSettings>(tenantId, FastFoodSettings.Key, ct) ?? FastFoodSettings.Default;
        var g = await business.GetAsync<GadgetSettings>(tenantId, GadgetSettings.Key, ct) ?? GadgetSettings.Default;
        return new CounterSettings(
            hardware?.GetPrinter(),
            new CounterSignIn(s.SignInStyle, s.AutoLockMinutes, s.MaxFailedAttempts, s.MinPinLength, s.ApprovalValidSeconds, hardware?.AutoSignInMilliseconds ?? 0),
            new CounterCash(c.ShiftRequired, c.SharedDrawer, c.BlindCount, c.DefaultStartingFund, c.VarianceThreshold),
            new CounterSelling(sell.DiscountLimitPercent, sell.ReceiptFooter),
            new CounterFood(f.DefaultOrderType, f.KitchenTickets, f.Tips),
            new CounterFastFood(fast.LateMinutes, fast.PrintKitchenTickets),
            new CounterGadgets(g.QuotationDays, g.ReservationDays, g.DepositRule, g.AskSalesperson));
    }

    /// <summary>Only the parts that changed, each checked and saved as a new version of the counter's setting; the counter's own pieces come last, because no transaction covers them.</summary>
    private async Task SaveAsync(Guid tenantId, CounterSettings before, CounterSettings after, CancellationToken ct)
    {
        if (after.SignIn is { } signIn && signIn != before.SignIn)
        {
            await security.SaveAsync(tenantId, signIn.On(await security.GetAsync(tenantId, ct)), null, ct);
        }

        if (after.Cash is { } drawer && drawer != before.Cash)
        {
            await cash.SaveAsync(tenantId, drawer.On(await cash.GetAsync(tenantId, ct)), null, ct);
        }

        if (after.Selling is { } selling && selling != before.Selling)
        {
            await sales.SaveAsync(tenantId, selling.On(await sales.GetAsync(tenantId, ct)), null, ct);
        }

        if (after.Food is { } carinderia && carinderia != before.Food)
        {
            await food.SaveAsync(tenantId, carinderia.On(await food.GetAsync(tenantId, ct)), null, ct);
        }

        if (after.FastFood is { } fast && fast != before.FastFood)
        {
            await business.SaveAsync(tenantId, FastFoodSettings.Key,
                fast.On(await business.GetAsync<FastFoodSettings>(tenantId, FastFoodSettings.Key, ct) ?? FastFoodSettings.Default), null, ct);
        }

        if (after.Gadgets is { } gadgets && gadgets != before.Gadgets)
        {
            await business.SaveAsync(tenantId, GadgetSettings.Key,
                gadgets.On(await business.GetAsync<GadgetSettings>(tenantId, GadgetSettings.Key, ct) ?? GadgetSettings.Default), null, ct);
        }

        if (hardware is null)
        {
            return;
        }

        if (after.SignIn is { } pause && pause.AutoSignInMilliseconds != before.SignIn?.AutoSignInMilliseconds)
        {
            hardware.AutoSignInMilliseconds = pause.AutoSignInMilliseconds;
        }

        if (after.Printer is { } printer && printer != before.Printer)
        {
            printer.Validate();
            hardware.SavePrinter(printer);
        }
    }

    /// <summary>Null also when it is another counter's: a backup restored on a new device brings the old one's along.</summary>
    private async Task<Shared?> SharedAsync(Guid deviceId, CancellationToken ct)
    {
        try
        {
            return await appSettings.GetAsync(AppSettingKeys.CounterSettingsShared, ct) is { Length: > 0 } json
                   && JsonSerializer.Deserialize<Shared>(json, Json) is { Sent: not null } shared && shared.DeviceId == deviceId ? shared : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private Task KeepAsync(Shared shared, CancellationToken ct) => appSettings.SetAsync(AppSettingKeys.CounterSettingsShared, JsonSerializer.Serialize(shared, Json), ct);
}
