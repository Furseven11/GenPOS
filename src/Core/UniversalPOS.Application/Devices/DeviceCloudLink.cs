using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Devices;

/// <summary>
/// Device side: keeps a valid access token in memory (never on disk), refreshing it with the rotating refresh
/// token and a fresh signature by the device key. Singleton.
/// </summary>
public sealed class DeviceTokenProvider(
    ICloudDeviceApi api,
    IDeviceKeyStore keys,
    IDeviceCredentialVault vault,
    IServiceScopeFactory scopes,
    IClock clock)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _accessExpiresAt;

    /// <summary>Called after enrolment so the first request does not need a refresh.</summary>
    public void Remember(TokenResponse tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        _accessToken = tokens.AccessToken;
        _accessExpiresAt = tokens.AccessTokenExpiresAt;
    }

    public void Forget()
    {
        _accessToken = null;
        _accessExpiresAt = default;
    }

    /// <returns>A valid access token, or null if this device is not linked.</returns>
    public async Task<string?> GetAccessTokenAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && _accessToken is not null && clock.UtcNow < _accessExpiresAt.AddSeconds(-30))
            {
                return _accessToken;
            }

            var stored = await vault.GetAsync(cancellationToken);
            if (stored is null)
            {
                return null;
            }

            try
            {
                var nonce = await api.GetNonceAsync(stored.DeviceId, cancellationToken);
                var signature = await keys.SignAsync(DeviceSigning.RefreshPayload(stored.DeviceId, nonce.Nonce), cancellationToken);
                var tokens = await api.RefreshAsync(
                    new RefreshTokenRequest(stored.DeviceId, stored.RefreshToken, nonce.Nonce, Convert.ToBase64String(signature)),
                    cancellationToken);

                // Save the rotated refresh token before using the access token: the old one is now spent.
                await vault.SaveAsync(new StoredDeviceCredential(stored.DeviceId, tokens.RefreshToken, tokens.RefreshTokenExpiresAt),
                    cancellationToken);
                Remember(tokens);
                await RecordAsync(AppSettingKeys.CloudLastTokenRefreshAt, null, cancellationToken);
                return _accessToken;
            }
            catch (CloudRequestException ex) when (ex.ProblemType is DeviceProblemTypes.DeviceRevoked or DeviceProblemTypes.TokenReuse)
            {
                Forget();
                await RecordAsync(AppSettingKeys.CloudRevokedAt, ex.ProblemType, cancellationToken);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RecordAsync(string key, string? problemType, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var settings = sp.GetRequiredService<IAppSettingsRepository>();
        var unitOfWork = sp.GetRequiredService<IUnitOfWork>();
        var audit = sp.GetRequiredService<IAuditLog>();
        var context = await sp.GetRequiredService<DeviceContextReader>().GetAsync(ct);

        await unitOfWork.ExecuteAsync(async c =>
        {
            if (key == AppSettingKeys.CloudRevokedAt && !string.IsNullOrEmpty(await settings.GetAsync(key, c)))
            {
                return; // keep the first revocation time: the read-only grace period counts from it
            }

            await settings.SetAsync(key, clock.UtcNow.ToString("O", CultureInfo.InvariantCulture), c);
            if (key == AppSettingKeys.CloudRevokedAt)
            {
                await settings.SetAsync(AppSettingKeys.CloudRevokedReason, problemType ?? string.Empty, c);
            }

            if (problemType is not null && context is not null)
            {
                await audit.AppendAsync(new AuditEntry("device.revoked_by_cloud", "device", context.DeviceId, context.TenantId,
                    context.BranchId, context.DeviceId, NewValues: AuditJson.Of(new { problemType })), c);
            }
        }, ct);
    }
}

/// <param name="ReadOnlyAt">When a refused device becomes (or became) read-only.</param>
/// <param name="SignInBroken">Refused because its sign-in got out of step, not because someone removed it.</param>
/// <param name="NeedsReconnect">The business is in the cloud but this device can't sign in any more: reconnect it with a device code.</param>
public sealed record CloudLinkStatus(
    bool IsLinked,
    bool JoinedExistingAccount,
    DateTimeOffset? LinkedAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset? LastTokenRefreshAt,
    bool IsReadOnly,
    DateTimeOffset? ReadOnlyAt = null,
    bool SignInBroken = false,
    bool NeedsReconnect = false);

public sealed record LinkBusinessCommand(string ActivationCode, string OwnerPassword);

/// <param name="ActivationCode">A code for a device of this store, from the portal's Devices page.</param>
public sealed record ReconnectDeviceCommand(string ActivationCode, string OwnerPassword);

public sealed record JoinAccountCommand(string ActivationCode, string DeviceName, DevicePlatform Platform, string AppVersion);

/// <summary>Device side: link this business to the cloud, join an existing account, and show the link status.</summary>
public sealed class DeviceCloudLinkHandler(
    IAuthorizationService authorization,
    DeviceContextReader deviceContext,
    DeviceAccessState accessState,
    ITenantRepository tenants,
    IBusinessProfileRepository profiles,
    IBranchRepository branches,
    IDeviceRepository devices,
    IUserRepository users,
    IAppSettingsRepository settings,
    ICredentialHasher hasher,
    ICloudDeviceApi api,
    IDeviceKeyStore keys,
    IDeviceCredentialVault vault,
    DeviceTokenProvider tokenProvider,
    IHardwareIdentity hardware,
    LicenceGate licences,
    IdentitySeeder identitySeeder,
    Catalog.CatalogSeeder catalogSeeder,
    ICurrentSession session,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public async Task<CloudLinkStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var context = await deviceContext.GetAsync(cancellationToken);
        var linkedAt = await ReadTimeAsync(AppSettingKeys.CloudLinkedAt, cancellationToken);
        var revokedAt = await accessState.GetRevokedAtAsync(cancellationToken);
        var stored = await vault.GetAsync(cancellationToken);
        var isLinked = linkedAt is not null && stored is not null;
        var inCloud = context is not null && await tenants.GetAsync(context.TenantId, cancellationToken) is { IsLinkedToCloud: true };
        var moved = await accessState.GetMovedAtAsync(cancellationToken) is not null;
        return new CloudLinkStatus(
            isLinked,
            await settings.GetAsync(AppSettingKeys.JoinedExistingAccount, cancellationToken) == "true",
            linkedAt,
            revokedAt,
            await ReadTimeAsync(AppSettingKeys.CloudLastTokenRefreshAt, cancellationToken),
            context is not null && await accessState.IsReadOnlyAsync(context.TenantId, cancellationToken),
            context is null ? null : await accessState.GetReadOnlyAtAsync(context.TenantId, cancellationToken),
            revokedAt is not null && await settings.GetAsync(AppSettingKeys.CloudRevokedReason, cancellationToken) == DeviceProblemTypes.TokenReuse,
            inCloud && !moved && (revokedAt is not null || !isLinked || stored!.RefreshTokenExpiresAt <= clock.UtcNow));
    }

    /// <summary>Checks the cloud still accepts this device (refreshes the token, calls <c>GET /api/devices/me</c>).</summary>
    public async Task<DeviceStatusResponse?> VerifyAsync(CancellationToken cancellationToken = default)
    {
        var token = await tokenProvider.GetAccessTokenAsync(forceRefresh: true, cancellationToken);
        return token is null ? null : await api.GetStatusAsync(token, cancellationToken);
    }

    /// <summary>"Link to account" in settings: registers this offline business, store and device in the cloud.</summary>
    public async Task LinkBusinessAsync(LinkBusinessCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await EnsureOwnerAsync(command.OwnerPassword, cancellationToken);
        var tenant = await tenants.GetAsync(actor.TenantId, cancellationToken) ?? throw new ValidationException("Business not found.");
        var profile = await profiles.GetByTenantAsync(actor.TenantId, cancellationToken) ?? throw new ValidationException("Business profile not found.");
        var branch = await branches.GetAsync(actor.BranchId, cancellationToken) ?? throw new ValidationException("Branch not found.");
        var device = await devices.GetAsync(actor.DeviceId, cancellationToken) ?? throw new ValidationException("Device not found.");
        if (await GetStatusAsync(cancellationToken) is { IsLinked: true, RevokedAt: null })
        {
            throw new ValidationException("This device is already linked to a cloud account.");
        }

        var snapshot = new BusinessSnapshotDto(tenant.Id, tenant.Code, tenant.Name, profile.Id, profile.LegalName, profile.TradeName,
            profile.CurrencyCode, profile.TimeZone, branch.Id, branch.Code, branch.Name, branch.Address, branch.TimeZone);
        var response = await EnrolAsync(command.ActivationCode, device.Id, device.DeviceName, device.Platform, device.AppVersion, snapshot,
            cancellationToken);

        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (!tenant.IsLinkedToCloud)
            {
                tenant.MarkLinkedToCloud(clock.UtcNow);
            }

            await MarkLinkedAsync(ct);
            await KeepLicenceAsync(response, ct);
            await auditLog.AppendAsync(new AuditEntry("business.linked_to_cloud", "tenant", tenant.Id, tenant.Id, branch.Id, device.Id,
                actor.UserId, NewValues: AuditJson.Of(new { response.TenantId, response.BranchId, response.DeviceId })), ct);
        }, cancellationToken);
        session.ApplyPlan(await licences.NotInPlanAsync(cancellationToken));
    }

    /// <summary>
    /// Puts a device the cloud no longer accepts back on its account with a device code for its own store. The device keeps
    /// its records, receipt numbers and waiting uploads; it gets a new key and sign-in. Works while the device is read-only.
    /// </summary>
    public async Task ReconnectAsync(ReconnectDeviceCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await EnsureOwnerAsync(command.OwnerPassword, cancellationToken);
        if (await GetStatusAsync(cancellationToken) is not { NeedsReconnect: true })
        {
            throw new ValidationException("This device does not need to be reconnected.");
        }

        var device = await devices.GetAsync(actor.DeviceId, cancellationToken) ?? throw new ValidationException("Device not found.");
        var response = await EnrolAsync(command.ActivationCode, device.Id, device.DeviceName, device.Platform, device.AppVersion, null,
            cancellationToken, actor.BranchId);

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await MarkLinkedAsync(ct);
            await KeepLicenceAsync(response, ct);
            await auditLog.AppendAsync(new AuditEntry("device.reconnected", "device", device.Id, actor.TenantId, actor.BranchId, device.Id,
                actor.UserId), ct);
        }, cancellationToken);
        session.ApplyPlan(await licences.NotInPlanAsync(cancellationToken));
    }

    /// <param name="allowMoved">Also on a device whose data went to another device: such a device can only be transferred or reset.</param>
    internal async Task<Actor> EnsureOwnerAsync(string? ownerPassword, CancellationToken ct, bool allowMoved = false)
    {
        var actor = await authorization.EnsureAsync(Permissions.BusinessLink, null, ct);
        if (!allowMoved && await accessState.GetMovedAtAsync(ct) is not null)
        {
            throw new ValidationException("This device's data was moved to another device, so it can't be linked again.");
        }

        var user = await users.GetAsync(actor.UserId, ct);
        return user?.PasswordHash is null || hasher.Verify(user.PasswordHash, ownerPassword ?? string.Empty) == CredentialCheck.Failed
            ? throw new ValidationException("The owner password is wrong.")
            : actor;
    }

    private async Task MarkLinkedAsync(CancellationToken ct)
    {
        await settings.SetAsync(AppSettingKeys.CloudLinkedAt, Now(), ct);
        await settings.SetAsync(AppSettingKeys.CloudLastTokenRefreshAt, Now(), ct);
        await settings.SetAsync(AppSettingKeys.CloudRevokedAt, string.Empty, ct);
        await settings.SetAsync(AppSettingKeys.CloudRevokedReason, string.Empty, ct);
    }

    /// <summary>
    /// "Link to account" at first run: enrols a brand-new device into an existing store and stores the business
    /// snapshot locally. The next step is the owner's PIN and password for this device (<see cref="JoinedOwnerHandler"/>).
    /// </summary>
    public async Task JoinAccountAsync(JoinAccountCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (await tenants.AnyAsync(cancellationToken))
        {
            throw new ValidationException("This device already has a business.");
        }

        var deviceId = ids.NewId();
        var response = await EnrolAsync(command.ActivationCode, deviceId, command.DeviceName, command.Platform, command.AppVersion, null,
            cancellationToken);
        var s = response.Business;
        var now = clock.UtcNow;

        await unitOfWork.ExecuteAsync(async ct =>
        {
            try
            {
                var tenant = new Tenant(s.TenantId, s.TenantCode, s.TenantName, now);
                tenant.MarkLinkedToCloud(now);
                var profile = new BusinessProfile(s.BusinessProfileId, s.TenantId, s.LegalName, s.TradeName, null, now, s.CurrencyCode, s.TimeZone);
                var branch = new Branch(s.BranchId, s.TenantId, s.BranchCode, s.BranchName, s.BranchAddress, now, s.BranchTimeZone);
                var device = new Device(deviceId, branch, command.DeviceName, command.Platform, command.AppVersion, now);
                tenants.Add(tenant);
                profiles.Add(profile);
                branches.Add(branch);
                devices.Add(device);
            }
            catch (DomainException ex)
            {
                throw new ValidationException(ex.Message, ex);
            }

            // The built-in roles, units and taxes must be here before the first download: records that need them would wait.
            await identitySeeder.EnsureAsync(s.TenantId, now, null, ct);
            await catalogSeeder.EnsureAsync(s.TenantId, now, ct);

            // The business, store and device already exist in the cloud, so no outbox events are written for them.
            await settings.SetAsync(AppSettingKeys.CurrentTenantId, s.TenantId.ToString(), ct);
            await settings.SetAsync(AppSettingKeys.CurrentBranchId, s.BranchId.ToString(), ct);
            await settings.SetAsync(AppSettingKeys.CurrentDeviceId, deviceId.ToString(), ct);
            await settings.SetAsync(AppSettingKeys.JoinedExistingAccount, "true", ct);
            await settings.SetAsync(AppSettingKeys.CloudLinkedAt, Now(), ct);
            await settings.SetAsync(AppSettingKeys.CloudLastTokenRefreshAt, Now(), ct);
            await KeepLicenceAsync(response, ct);
            await auditLog.AppendAsync(new AuditEntry("device.joined_account", "device", deviceId, s.TenantId, s.BranchId, deviceId,
                NewValues: AuditJson.Of(new { s.TenantCode, s.BranchCode })), ct);
        }, cancellationToken);
    }

    private async Task<EnrolDeviceResponse> EnrolAsync(string code, Guid deviceId, string deviceName, DevicePlatform platform,
        string appVersion, BusinessSnapshotDto? snapshot, CancellationToken ct, Guid? expectedBranchId = null)
    {
        if (string.IsNullOrWhiteSpace(code) || DeviceSigning.NormalizeCode(code).Length != 12)
        {
            throw new ValidationException("Enter the 12-character activation code, e.g. ABCD-EFGH-JKMN.");
        }

        var publicKey = await keys.CreateKeyAsync(ct);
        var unsigned = new EnrolDeviceRequest(code, new DeviceInfoDto(deviceId, deviceName, platform.ToString(), appVersion, hardware.Hash, expectedBranchId), snapshot,
            publicKey, string.Empty);
        var signature = await keys.SignAsync(DeviceSigning.EnrolmentPayload(unsigned), ct);
        var response = await api.EnrolAsync(unsigned with { Signature = Convert.ToBase64String(signature) }, ct);

        await vault.SaveAsync(new StoredDeviceCredential(response.DeviceId, response.Tokens.RefreshToken,
            response.Tokens.RefreshTokenExpiresAt), ct);
        tokenProvider.Remember(response.Tokens);
        return response;
    }

    private Task KeepLicenceAsync(EnrolDeviceResponse response, CancellationToken ct) =>
        response.Licence is { } licence ? licences.KeepAsync(licence, response.DeviceId, response.TenantId, ct) : Task.CompletedTask;

    private string Now() => clock.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    private async Task<DateTimeOffset?> ReadTimeAsync(string key, CancellationToken ct) =>
        DateTimeOffset.TryParse(await settings.GetAsync(key, ct), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)
            ? t.ToUniversalTime()
            : null;
}
