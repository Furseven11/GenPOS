using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Application.Licensing;

/// <summary>The last licence read, so its signature is checked once and not on every command. Singleton.</summary>
public sealed class LicenceCache
{
    private volatile Tuple<string, DeviceLicence?>? _last;

    internal DeviceLicence? Get(string stored, Func<string, DeviceLicence?> read)
    {
        if (_last is { } last && last.Item1 == stored)
        {
            return last.Item2;
        }

        var licence = read(stored);
        _last = Tuple.Create(stored, licence);
        return licence;
    }
}

/// <summary>
/// Device side: what the plan allows right now (docs/SPRINT-11.md §4). Works offline from the licence the server signed last.
/// Without a licence (business never linked, or an older server) nothing is limited. Only new sales and the plan's extra
/// features are ever held back; viewing, exporting, backups, readings and uploads never are.
/// </summary>
public sealed class LicenceGate(IAppSettingsRepository settings, IDeviceSignatureVerifier signatures, LicenceCache cache, IClock clock,
    IBusinessSettingsStore businessSettings)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The licence, without the modules whose own end date has passed.</summary>
    public async Task<DeviceLicence?> GetAsync(CancellationToken cancellationToken = default) =>
        await settings.GetAsync(AppSettingKeys.CloudLicence, cancellationToken) is { Length: > 0 } stored && cache.Get(stored, Read) is { } licence
            ? licence.ModuleEnds is null ? licence : licence.At(await NowAsync(licence, cancellationToken))
            : null;

    /// <summary>
    /// The later of the device's clock, the time the licence was signed and the latest time seen before: setting the clock back
    /// does not make a trial longer.
    /// </summary>
    public async Task<DateTimeOffset> NowAsync(DeviceLicence licence, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(licence);
        var now = clock.UtcNow > licence.IssuedAt ? clock.UtcNow : licence.IssuedAt;
        return await SeenAsync(cancellationToken) is { } seen && seen > now ? seen : now;
    }

    public async Task<LicenceStage> StageAsync(CancellationToken cancellationToken = default) =>
        await GetAsync(cancellationToken) is { } licence ? licence.StageAt(await NowAsync(licence, cancellationToken)) : LicenceStage.Active;

    /// <summary>Rights the plan leaves out. The till's own right stays, so sales can still be viewed; see <see cref="EnsureCanSellAsync"/>.</summary>
    public async Task<IReadOnlySet<string>> NotInPlanAsync(CancellationToken cancellationToken = default)
    {
        if (await GetAsync(cancellationToken) is not { } licence)
        {
            return FrozenSet<string>.Empty;
        }

        var blocked = Permissions.All.Select(p => p.Key).Where(p => !licence.Allows(p)).ToHashSet(StringComparer.Ordinal);
        if (licence.StageAt(await NowAsync(licence, cancellationToken)) == LicenceStage.NoNewSales)
        {
            blocked.Add(Permissions.ServicesSell); // an e-wallet or bills transaction is a sale too
        }

        return blocked;
    }

    /// <summary>Why the plan does not allow <paramref name="permission"/>, or null when it does.</summary>
    public async Task<string?> RefusalAsync(string permission, CancellationToken cancellationToken = default)
    {
        if (await GetAsync(cancellationToken) is not { } licence)
        {
            return null;
        }

        if (!licence.Allows(permission))
        {
            return NotIncluded(licence, PlanFeatures.Of(permission)!);
        }

        return permission == Permissions.ServicesSell && await StageAsync(cancellationToken) == LicenceStage.NoNewSales
            ? LicenceText.NoNewSales(licence)
            : null;
    }

    public async Task EnsureCanSellAsync(CancellationToken cancellationToken = default)
    {
        if (await GetAsync(cancellationToken) is { } licence && await StageAsync(cancellationToken) == LicenceStage.NoNewSales)
        {
            throw new ValidationException(LicenceText.NoNewSales(licence));
        }
    }

    public async Task EnsureFeatureAsync(string feature, CancellationToken cancellationToken = default)
    {
        if (await GetAsync(cancellationToken) is { } licence && !licence.Includes(feature))
        {
            throw new ValidationException(NotIncluded(licence, feature));
        }
    }

    public async Task EnsureRoomForStoreAsync(int stores, CancellationToken cancellationToken = default)
    {
        if (await GetAsync(cancellationToken) is { MaxStores: { } max } licence && stores >= max)
        {
            throw new ValidationException($"The {licence.PlanName} plan is for {max} {(max == 1 ? "store" : "stores")}. {LicenceText.Contact}");
        }
    }

    /// <summary>
    /// The modules that work on this device (docs/SPRINT-12.md §1): bought, switched on for the store on the portal, and chosen in
    /// "What does this store sell?". A store that never made that choice works as before modules existed.
    /// </summary>
    public async Task<ActiveModules> ModulesAsync(IFoodSettingsRepository foodSettings, Guid tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(foodSettings);
        var licence = await GetAsync(cancellationToken);
        bool OnPortal(string module) => licence?.StoreOn?.Contains(module) == true; // so a new counter of a computer shop sells computers at once
        var chosen = await ChosenModulesAsync(tenantId, cancellationToken)
                     ?? new StoreModuleChoice(true, (await foodSettings.GetAsync(tenantId, cancellationToken)).Enabled || OnPortal(PlanFeatures.Food),
                         OnPortal(PlanFeatures.FastFood), true, OnPortal(PlanFeatures.Gadgets));
        bool Allowed(string module) => licence?.Includes(module) ?? true;
        var food = chosen.Food && Allowed(PlanFeatures.Food);
        var fast = chosen.FastFood && Allowed(PlanFeatures.FastFood);
        return new ActiveModules(chosen.Store && Allowed(PlanFeatures.Store), food, fast, chosen.EServices && Allowed(PlanFeatures.EServices),
            (food || fast) && Allowed(PlanFeatures.Recipes), chosen.Gadgets && Allowed(PlanFeatures.Gadgets));
    }

    /// <summary>The store's saved answer to "What does this store sell?", or null when it was never asked.</summary>
    public async Task<StoreModuleChoice?> ChosenModulesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await settings.GetAsync(AppSettingKeys.CurrentBranchId, cancellationToken) is { } text && Guid.TryParse(text, out var branch)
        && await businessSettings.GetAsync<StoreModuleSettings>(tenantId, StoreModuleSettings.Key, cancellationToken) is { } saved
            ? saved.Stores.GetValueOrDefault(branch)
            : null;

    /// <summary>
    /// Food service settings as the modules allow them: on when the store sells as a carinderia or as fast food, off otherwise.
    /// </summary>
    public async Task<FoodSettings> FoodAsync(IFoodSettingsRepository foodSettings, Guid tenantId, CancellationToken cancellationToken = default)
    {
        var food = await foodSettings.GetAsync(tenantId, cancellationToken);
        var on = (await ModulesAsync(foodSettings, tenantId, cancellationToken)).AnyFood;
        return food.Enabled == on ? food : food with { Enabled = on };
    }

    /// <summary>Keeps a licence from the server. Call it inside a unit of work. A licence that is not this device's is refused.</summary>
    public async Task KeepAsync(SignedLicence licence, Guid deviceId, Guid tenantId, CancellationToken cancellationToken = default)
    {
        var stored = JsonSerializer.Serialize(licence, Json);
        var read = Read(stored);
        if (read is null || read.DeviceId != deviceId || read.TenantId != tenantId)
        {
            throw new CloudRequestException(string.Empty, 502, "The cloud sent a plan that is not for this device.");
        }

        if (await GetAsync(cancellationToken) is { } current && current.IssuedAt > read.IssuedAt && current.DeviceId == deviceId
            && current.TenantId == tenantId)
        {
            return; // an older answer arriving late
        }

        await settings.SetAsync(AppSettingKeys.CloudLicence, stored, cancellationToken);
        await settings.SetAsync(AppSettingKeys.CloudLicenceSeenAt, Text(read.IssuedAt), cancellationToken); // the server's time puts a wrong clock right
    }

    /// <summary>Remembers how late it already was. Call it inside a unit of work, now and then.</summary>
    public async Task RememberTimeAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        if (await GetAsync(cancellationToken) is { EndsAt: not null } && (await SeenAsync(cancellationToken) is not { } seen || now > seen.AddHours(1)))
        {
            await settings.SetAsync(AppSettingKeys.CloudLicenceSeenAt, Text(now), cancellationToken);
        }
    }

    private DeviceLicence? Read(string stored)
    {
        try
        {
            if (JsonSerializer.Deserialize<SignedLicence>(stored, Json) is not { Payload: not null } signed ||
                !signatures.Verify(signed.PublicKey, LicenceSigning.Bytes(signed.Payload), signed.Signature) ||
                JsonSerializer.Deserialize<LicencePayload>(signed.Payload, Json) is not { } p)
            {
                return null;
            }

            return new DeviceLicence(p.DeviceId, p.TenantId, p.PlanCode, p.PlanName, p.Features ?? [], p.MaxStores, p.MaxDevices, p.Suspended,
                p.EndsAt, p.GraceDays, p.IssuedAt, p.Off, p.StoreOff, p.ModuleEnds, p.StoreOn);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<DateTimeOffset?> SeenAsync(CancellationToken ct) =>
        DateTimeOffset.TryParse(await settings.GetAsync(AppSettingKeys.CloudLicenceSeenAt, ct), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToUniversalTime()
            : null;

    private static string Text(DateTimeOffset at) => at.ToString("O", CultureInfo.InvariantCulture);

    private static string NotIncluded(DeviceLicence licence, string feature) => licence.Bought(feature)
        ? $"{PlanFeatures.Describe(feature)} is switched off for this branch. The owner can switch it on in the portal, under Stores and modules."
        : $"{PlanFeatures.Describe(feature)} is not included in the {licence.PlanName} plan. {LicenceText.Contact}";
}

/// <summary>What the app shows about the plan.</summary>
/// <param name="NoticeTitle">Set when the user must know something: ending soon, ended, or no new sales.</param>
public sealed record LicenceView(LicenceStage Stage, string PlanName, string Summary, string? NoticeTitle, string? Notice);

/// <summary>Device side: the plan on the Cloud account screen and the notice on Home.</summary>
public sealed class LicenceStatusHandler(LicenceGate gate, DeviceContextReader context, IBusinessProfileRepository profiles)
{
    /// <summary>Null when this device has no licence (not linked).</summary>
    public async Task<LicenceView?> GetAsync(CancellationToken cancellationToken = default)
    {
        if (await gate.GetAsync(cancellationToken) is not { } licence)
        {
            return null;
        }

        var tenant = (await context.GetRequiredAsync(cancellationToken)).TenantId;
        var zone = StoreTimeZone((await profiles.GetByTenantAsync(tenant, cancellationToken))?.TimeZone);
        var stage = await gate.StageAsync(cancellationToken);
        return new LicenceView(stage, licence.PlanName, LicenceText.Summary(licence, zone), LicenceText.Title(licence, stage),
            LicenceText.Notice(licence, stage, zone));
    }

    private static TimeZoneInfo StoreTimeZone(string? id) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(id ?? Domain.Organization.BusinessProfile.DefaultTimeZone, out var zone) ? zone : TimeZoneInfo.Utc;
}

internal static class LicenceText
{
    public const string Contact = "Contact us to change your plan.";

    public static string NoNewSales(DeviceLicence licence) => licence.Suspended
        ? "This account is suspended, so new sales are off. Your records are kept and you can still view and export them. Contact us to turn selling back on."
        : $"The {licence.PlanName} plan has ended, so new sales are off. Your records are kept and you can still view and export them. Contact us to keep selling.";

    public static string? Title(DeviceLicence licence, LicenceStage stage) => stage switch
    {
        LicenceStage.EndingSoon => $"{licence.PlanName} ends soon",
        LicenceStage.Grace => $"{licence.PlanName} has ended",
        LicenceStage.NoNewSales => licence.Suspended ? "Account suspended" : "New sales are off",
        _ => null,
    };

    public static string? Notice(DeviceLicence licence, LicenceStage stage, TimeZoneInfo zone) => stage switch
    {
        LicenceStage.EndingSoon => $"It ends on {Day(licence.EndsAt, zone)}. Contact us to keep selling after that.",
        LicenceStage.Grace => $"You can sell until {Day(licence.SalesStopAt, zone)}. Contact us before then to keep selling.",
        LicenceStage.NoNewSales => NoNewSales(licence),
        _ => null,
    };

    public static string Summary(DeviceLicence licence, TimeZoneInfo zone)
    {
        var parts = new List<string> { $"Plan: {licence.PlanName}" + (licence.EndsAt is null ? "." : $", until {Day(licence.EndsAt, zone)}.") };
        if (licence.MaxStores is not null || licence.MaxDevices is not null)
        {
            parts.Add($"For {Count(licence.MaxStores, "store")} and {Count(licence.MaxDevices, "device")}.");
        }

        var missing = PlanFeatures.All.Where(f => !licence.Bought(f)).Select(PlanFeatures.Describe).ToList();
        if (missing.Count > 0)
        {
            parts.Add($"Not included: {string.Join("; ", missing)}.");
        }

        var off = PlanFeatures.StoreModules.Where(f => licence.Bought(f) && licence.IsOffForStore(f)).Select(PlanFeatures.Describe).ToList();
        if (off.Count > 0)
        {
            parts.Add($"Switched off for this branch: {string.Join("; ", off)}.");
        }

        return string.Join(' ', parts);
    }

    private static string Count(int? max, string what) => max switch
    {
        null => $"any number of {what}s",
        1 => $"1 {what}",
        _ => $"{max} {what}s",
    };

    private static string Day(DateTimeOffset? at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at!.Value, zone).ToString("MMM d, yyyy, h:mm tt", CultureInfo.InvariantCulture);
}
