using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Devices;

public sealed record CreatedActivationCode(string Code, ActivationCodeKind Kind, DateTimeOffset ExpiresAt, string? TenantCode, string? BranchCode);

/// <summary>Server side: owner/admin CLI creates one-time activation codes (docs/SPRINT-02.md).</summary>
public sealed partial class CreateActivationCodeHandler(
    ICloudDeviceStore store,
    IAccountStore accounts,
    DeviceTokenOptions options,
    IIdGenerator ids,
    IClock clock,
    ILogger<CreateActivationCodeHandler> logger)
{
    /// <param name="accountId">Link-business codes: the signed-up account. Left out by the server's admin command, which opens a new one.</param>
    /// <param name="planCode">Plan of that new account; unlimited when left out.</param>
    /// <param name="forMove">A counter of the business is moving: it leaves its place first, so a full plan is no reason to refuse. Joining checks again.</param>
    public async Task<CreatedActivationCode> HandleAsync(ActivationCodeKind kind, string? tenantCode, string? branchCode,
        int? validHours = null, string? note = null, CancellationToken cancellationToken = default, Guid? accountId = null, string? planCode = null,
        bool forMove = false)
    {
        Guid? tenantId = null;
        Guid? branchId = null;
        if (kind == ActivationCodeKind.JoinBranch)
        {
            var tenant = await store.GetTenantByCodeAsync((tenantCode ?? string.Empty).Trim().ToUpperInvariant(), cancellationToken)
                         ?? throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 404, $"Business '{tenantCode}' not found.");
            var branch = await store.GetBranchByCodeAsync(tenant.Id, (branchCode ?? string.Empty).Trim().ToUpperInvariant(), cancellationToken)
                         ?? throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 404, $"Store '{branchCode}' not found.");
            if (branch.Status != BranchStatus.Active)
            {
                throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 400, "That store is closed.");
            }

            if (!forMove)
            {
                await PlanLimits.EnsureRoomForDeviceAsync(accounts, tenant.Id, null, cancellationToken);
            }

            (tenantId, branchId) = (tenant.Id, branch.Id);
        }

        var newAccount = kind == ActivationCodeKind.LinkBusiness && accountId is null;
        planCode = string.IsNullOrWhiteSpace(planCode) ? DefaultPlan : planCode.Trim().ToUpperInvariant();
        if (newAccount)
        {
            if ((await accounts.PlansAsync(cancellationToken)).All(p => p.Code != planCode))
            {
                throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 400, $"There is no plan '{planCode}'.");
            }

            accountId = ids.NewId();
        }

        var code = CloudSecrets.NewActivationCode();
        var now = clock.UtcNow;
        var hours = validHours ?? options.ActivationCodeHours;
        if (hours is < 1 or > 168)
        {
            throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 400, "Validity must be 1–168 hours.");
        }

        var entity = new ActivationCode(ids.NewId(), CloudSecrets.Hash(DeviceSigning.NormalizeCode(code)), kind, tenantId, branchId,
            now, now.AddHours(hours), note, kind == ActivationCodeKind.LinkBusiness ? accountId : null);
        await store.ExecuteAsync(async ct =>
        {
            if (newAccount)
            {
                await accounts.CreateAsync(accountId!.Value, planCode, null, now, ct);
            }

            store.Add(entity);
        }, cancellationToken);

        LogCreated(logger, entity.Id, kind, entity.ExpiresAt);
        return new CreatedActivationCode(code, kind, entity.ExpiresAt, tenantCode, branchCode);
    }

    private const string DefaultPlan = "UNLIMITED";

    [LoggerMessage(Level = LogLevel.Information, Message = "Activation code {CodeId} ({Kind}) created, expires {ExpiresAt}")]
    private static partial void LogCreated(ILogger logger, Guid codeId, ActivationCodeKind kind, DateTimeOffset expiresAt);
}

/// <summary>Server side of <c>POST /api/devices/enrol</c>.</summary>
public sealed partial class EnrolDeviceHandler(
    ICloudDeviceStore store,
    ITenantScope tenantScope,
    IDeviceSignatureVerifier signatures,
    DeviceTokenIssuer tokens,
    IAccountStore accounts,
    DeviceLicenceIssuer licences,
    IIdGenerator ids,
    IClock clock,
    ILogger<EnrolDeviceHandler> logger)
{
    public async Task<EnrolDeviceResponse> HandleAsync(EnrolDeviceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Device);
        var now = clock.UtcNow;

        // The account is not known yet: the database shows only the one code this device presents.
        var codeHash = CloudSecrets.Hash(DeviceSigning.NormalizeCode(request.ActivationCode));
        tenantScope.PresentCode(codeHash);
        var code = await store.FindActivationCodeAsync(codeHash, cancellationToken);
        if (code is null || code.UsedAt is not null)
        {
            LogRefused(logger, request.Device.DeviceId, "code_invalid");
            throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 400, "This activation code is not valid or was already used.");
        }

        if (code.IsExpired(now))
        {
            LogRefused(logger, request.Device.DeviceId, "code_expired");
            throw new CloudRequestException(DeviceProblemTypes.CodeExpired, 400, "This activation code has expired. Create a new one.");
        }

        if (!signatures.IsSupportedPublicKey(request.PublicKey) ||
            !signatures.Verify(request.PublicKey, DeviceSigning.EnrolmentPayload(request), request.Signature))
        {
            LogRefused(logger, request.Device.DeviceId, "signature_invalid");
            throw new CloudRequestException(DeviceProblemTypes.SignatureInvalid, 400, "The device signature is not valid.");
        }

        EnrolDeviceResponse? response = null;
        await store.ExecuteAsync(async ct =>
        {
            var (tenant, profile, branch) = code.Kind == ActivationCodeKind.LinkBusiness
                ? await CreateBusinessAsync(code, request, now, ct)
                : await LoadBranchAsync(code, request, ct);

            if (await store.TenantOfDeviceAsync(request.Device.DeviceId, ct) is { } owner && owner != tenant.Id)
            {
                throw Conflict("This device id belongs to another business.");
            }

            if (request.Device.ExpectedBranchId is { } expected && expected != branch.Id)
            {
                throw Conflict("This code is for another store. Make a code for this device's own store.");
            }

            var device = await store.GetDeviceAsync(request.Device.DeviceId, ct);
            if (device is not null && await store.IsContinuedByAnotherCounterAsync(device.Id, ct))
            {
                // Two devices must never issue the same receipt numbers.
                throw Conflict("Another counter already continues this device's receipt numbers, so it can't be connected again.");
            }

            if (device is null)
            {
                device = Try(() => new Device(request.Device.DeviceId, branch, request.Device.DeviceName, ParsePlatform(request.Device.Platform),
                    request.Device.AppVersion, now));
                store.Add(device);
            }
            else if (device.BranchId != branch.Id)
            {
                device.MoveToBranch(branch, now);
            }

            var credential = await store.GetCredentialAsync(device.Id, ct);
            if (credential is null)
            {
                store.Add(new DeviceCredential(ids.NewId(), device.Id, tenant.Id, branch.Id, request.PublicKey, DeviceSigning.Algorithm, now));
            }
            else if (credential.IsActive && await store.HasLiveRefreshTokenAsync(device.Id, now, ct))
            {
                throw Conflict("This device is already enrolled. Revoke it first to enrol it again.");
            }
            else
            {
                // Blocked, or still allowed but with no sign-in left that works (reuse or expiry): only a new code helps.
                credential.Revoke("sign-in ended; connected again", now);
                credential.Reactivate(request.PublicKey, branch.Id, now);
                await store.RevokeRefreshTokensAsync(device.Id, null, now, ct);
            }

            await PlanLimits.EnsureRoomForDeviceAsync(accounts, tenant.Id, device.Id, ct);
            code.MarkUsed(device.Id, now);
            var issued = tokens.IssueNewFamily(device.Id, tenant.Id, branch.Id, now);
            response = new EnrolDeviceResponse(device.Id, tenant.Id, branch.Id, Snapshot(tenant, profile, branch), issued,
                await licences.IssueAsync(device.Id, tenant.Id, branch.Id, ct));
        }, cancellationToken);

        LogEnrolled(logger, request.Device.DeviceId, response!.TenantId, response.BranchId, code.Kind);
        return response;
    }

    internal static BusinessSnapshotDto Snapshot(Tenant tenant, BusinessProfile profile, Branch branch) => new(
        tenant.Id, tenant.Code, tenant.Name, profile.Id, profile.LegalName, profile.TradeName, profile.CurrencyCode, profile.TimeZone,
        branch.Id, branch.Code, branch.Name, branch.Address, branch.TimeZone);

    private async Task<(Tenant, BusinessProfile, Branch)> CreateBusinessAsync(ActivationCode code, EnrolDeviceRequest request, DateTimeOffset now, CancellationToken ct)
    {
        var b = request.Business ?? throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 400,
            "This code links an offline business; the business details are missing.");

        switch (await store.FindBusinessClashAsync(b.TenantId, b.TenantCode.Trim().ToUpperInvariant(), ct))
        {
            case BusinessClash.SameBusiness:
                throw Conflict("This business is already linked to a cloud account.");
            case BusinessClash.CodeInUse:
                throw Conflict($"The business code '{b.TenantCode}' is already used by another account. Change it in Business settings, then link again.");
        }

        var tenant = Try(() => new Tenant(b.TenantId, b.TenantCode, b.TenantName, now));
        tenantScope.Enter(tenant.Id); // a new account: nothing of anyone else can be behind this id
        tenant.MarkLinkedToCloud(now);
        var profile = Try(() => new BusinessProfile(b.BusinessProfileId, tenant.Id, b.LegalName, b.TradeName, null, now, b.CurrencyCode, b.TimeZone));
        var branch = Try(() => new Branch(b.BranchId, tenant.Id, b.BranchCode, b.BranchName, b.BranchAddress, now, b.BranchTimeZone));
        store.Add(tenant);
        store.Add(profile);
        store.Add(branch);

        var started = code.AccountId is { } account
            ? await accounts.StartAsync(account, tenant.Id, request.Device.HardwareHash, now, ct)
            : StartAccountResult.NotFound;
        return started switch
        {
            StartAccountResult.Started => (tenant, profile, branch),
            StartAccountResult.Suspended => throw new CloudRequestException(DeviceProblemTypes.PlanLimit, 409, "This account is suspended. Contact support."),
            StartAccountResult.DeviceUnknown => throw new CloudRequestException(DeviceProblemTypes.PlanLimit, 409,
                "The free trial needs TindahanMate 0.23.0 or later. Update the app, then use the same code."),
            StartAccountResult.DeviceHadTrial => throw new CloudRequestException(DeviceProblemTypes.PlanLimit, 409,
                "This device already had a free trial. Ask for a paid plan to link it."),
            StartAccountResult.AlreadyStarted => throw Conflict("This account already has a business. Add this device with a device code from the portal."),
            _ => throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 400, "This activation code is no longer valid. Create a new one."),
        };
    }

    private async Task<(Tenant, BusinessProfile, Branch)> LoadBranchAsync(ActivationCode code, EnrolDeviceRequest request, CancellationToken ct)
    {
        if (request.Business is not null)
        {
            throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 400,
                "This code adds a counter to a business that is already in the cloud. This device has its own business: in App settings, open Transfer or reset this device and type the code there.");
        }

        tenantScope.Enter(code.TenantId!.Value);
        var tenant = await store.GetTenantAsync(code.TenantId!.Value, ct) ?? throw Conflict("The business of this code no longer exists.");
        var profile = await store.GetProfileAsync(tenant.Id, ct) ?? throw Conflict("The business profile is missing.");
        var branch = await store.GetBranchAsync(code.BranchId!.Value, ct) ?? throw Conflict("The store of this code no longer exists.");
        if (branch.Status != BranchStatus.Active)
        {
            throw Conflict("The store of this code is closed.");
        }

        return (tenant, profile, branch);
    }

    private static DevicePlatform ParsePlatform(string platform) =>
        Enum.TryParse<DevicePlatform>(platform, ignoreCase: true, out var p) && Enum.IsDefined(p)
            ? p
            : throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 400, "Unknown device platform.");

    private static T Try<T>(Func<T> create)
    {
        try
        {
            return create();
        }
        catch (DomainException ex)
        {
            throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 400, ex.Message);
        }
    }

    private static CloudRequestException Conflict(string message) => new(DeviceProblemTypes.Conflict, 409, message);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {DeviceId} enrolled for tenant {TenantId} branch {BranchId} ({Kind})")]
    private static partial void LogEnrolled(ILogger logger, Guid deviceId, Guid tenantId, Guid branchId, ActivationCodeKind kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Enrolment refused for device {DeviceId}: {Reason}")]
    private static partial void LogRefused(ILogger logger, Guid deviceId, string reason);
}

/// <summary>Creates access + refresh token pairs (refresh stored as a hash only).</summary>
public sealed class DeviceTokenIssuer(ICloudDeviceStore store, IAccessTokenIssuer accessTokens, DeviceTokenOptions options, IIdGenerator ids)
{
    public TokenResponse IssueNewFamily(Guid deviceId, Guid tenantId, Guid branchId, DateTimeOffset now) =>
        Issue(deviceId, tenantId, branchId, ids.NewId(), now);

    public TokenResponse Issue(Guid deviceId, Guid tenantId, Guid branchId, Guid familyId, DateTimeOffset now)
    {
        var (access, accessExpires) = accessTokens.Issue(deviceId, tenantId, branchId);
        var refresh = CloudSecrets.NewToken();
        var refreshExpires = now.AddDays(options.RefreshTokenDays);
        store.Add(new DeviceRefreshToken(ids.NewId(), deviceId, familyId, CloudSecrets.Hash(refresh), now, refreshExpires));
        return new TokenResponse(access, accessExpires, refresh, refreshExpires);
    }
}

/// <summary>Server side of <c>POST /api/devices/token/nonce</c> and <c>POST /api/devices/token</c>.</summary>
public sealed partial class RefreshDeviceTokenHandler(
    ICloudDeviceStore store,
    ITenantScope tenantScope,
    IDeviceSignatureVerifier signatures,
    DeviceTokenIssuer tokens,
    DeviceTokenOptions options,
    IIdGenerator ids,
    IClock clock,
    ILogger<RefreshDeviceTokenHandler> logger)
{
    public async Task<TokenNonceResponse> IssueNonceAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var credential = await FindCredentialAsync(deviceId, cancellationToken);
        if (credential is null)
        {
            throw new CloudRequestException(DeviceProblemTypes.TokenInvalid, 401, "This device is not enrolled.");
        }

        if (!credential.IsActive)
        {
            throw Revoked();
        }

        var now = clock.UtcNow;
        var nonce = CloudSecrets.NewToken();
        var expires = now.AddSeconds(options.NonceSeconds);
        await store.ExecuteAsync(async ct =>
        {
            // Clear this device's spent and expired challenges first, so repeated anonymous calls can't pile up rows.
            await store.PruneNoncesAsync(deviceId, now, ct);
            store.Add(new DeviceNonce(ids.NewId(), deviceId, CloudSecrets.Hash(nonce), expires));
        }, cancellationToken);
        return new TokenNonceResponse(nonce, expires);
    }

    public async Task<TokenResponse> RefreshAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.UtcNow;
        CloudRequestException? failure = null;
        TokenResponse? result = null;

        await store.ExecuteAsync(async ct =>
        {
            var credential = await FindCredentialAsync(request.DeviceId, ct);
            var token = await store.FindRefreshTokenAsync(CloudSecrets.Hash(request.RefreshToken), ct);
            if (token is null || credential is null || token.DeviceId != request.DeviceId)
            {
                failure = new(DeviceProblemTypes.TokenInvalid, 401, "The refresh token is not valid.");
                return;
            }

            if (!credential.IsActive)
            {
                failure = Revoked();
                return;
            }

            var nonce = await store.FindNonceAsync(request.DeviceId, CloudSecrets.Hash(request.Nonce), ct);
            if (nonce is null || !signatures.Verify(credential.PublicKeySpki, DeviceSigning.RefreshPayload(request.DeviceId, request.Nonce),
                    request.Signature))
            {
                failure = new(DeviceProblemTypes.SignatureInvalid, 401, "The device signature is not valid.");
                return;
            }

            if (!nonce.TryUse(now))
            {
                failure = new(DeviceProblemTypes.TokenInvalid, 401, "The challenge has expired. Try again.");
                return;
            }

            if (token is { UsedAt: not null, RevokedAt: null } && now < token.ExpiresAt && !await store.WasFamilyUsedAfterAsync(token, ct))
            {
                // The answer to the last refresh never arrived (connection lost, app closed), so the device still holds the
                // old token. The signature above proves it is the enrolled device: replace the token it never received.
                await store.RevokeUnusedTokensAsync(token.FamilyId, now, ct);
                LogAnswerLost(logger, request.DeviceId);
                result = tokens.Issue(credential.DeviceId, credential.TenantId, credential.BranchId, token.FamilyId, now);
                return;
            }

            if (token.IsSpent)
            {
                // An older rotated token came back: it was copied. Kill the whole family (docs/SECURITY.md §3).
                await store.RevokeRefreshTokensAsync(request.DeviceId, token.FamilyId, now, ct);
                LogReuse(logger, request.DeviceId, token.FamilyId);
                failure = new(DeviceProblemTypes.TokenReuse, 401, "This sign-in was already used. The device must be linked again.");
                return;
            }

            if (now >= token.ExpiresAt)
            {
                failure = new(DeviceProblemTypes.TokenInvalid, 401, "The device sign-in has expired. Link the device again.");
                return;
            }

            token.MarkUsed(now);
            result = tokens.Issue(credential.DeviceId, credential.TenantId, credential.BranchId, token.FamilyId, now);
        }, cancellationToken);

        return failure is not null ? throw failure : result!;
    }

    /// <summary>
    /// Before a device has a token, its id says which account to look in. That gives it nothing yet: it still has to hold the
    /// refresh token and sign the challenge with its own key.
    /// </summary>
    private async Task<DeviceCredential?> FindCredentialAsync(Guid deviceId, CancellationToken ct)
    {
        if (await store.TenantOfDeviceAsync(deviceId, ct) is not { } tenantId)
        {
            return null;
        }

        tenantScope.Enter(tenantId);
        return await store.GetCredentialAsync(deviceId, ct);
    }

    private static CloudRequestException Revoked() =>
        new(DeviceProblemTypes.DeviceRevoked, 401, "This device was revoked by the business owner.");

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {DeviceId} never got its last sign-in answer; issued a new one")]
    private static partial void LogAnswerLost(ILogger logger, Guid deviceId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refresh token reuse for device {DeviceId}; family {FamilyId} revoked")]
    private static partial void LogReuse(ILogger logger, Guid deviceId, Guid familyId);
}

/// <summary>Server side: revoke a lost or retired device (admin CLI).</summary>
public sealed partial class RevokeDeviceHandler(ICloudDeviceStore store, IClock clock, ILogger<RevokeDeviceHandler> logger)
{
    public async Task HandleAsync(Guid deviceId, string reason, CancellationToken cancellationToken = default)
    {
        await store.ExecuteAsync(async ct =>
        {
            var credential = await store.GetCredentialAsync(deviceId, ct)
                             ?? throw new CloudRequestException(DeviceProblemTypes.TokenInvalid, 404, "No enrolled device with that id.");
            credential.Revoke(string.IsNullOrWhiteSpace(reason) ? "revoked by owner" : reason, clock.UtcNow);
            await store.RevokeRefreshTokensAsync(deviceId, null, clock.UtcNow, ct);
        }, cancellationToken);
        LogRevoked(logger, deviceId);
    }

    public Task<IReadOnlyList<DeviceListItem>> ListAsync(CancellationToken cancellationToken = default) =>
        store.ListDevicesAsync(cancellationToken);

    /// <summary>Used by the JWT validation hook: a revoked device is refused even with an unexpired access token.</summary>
    public async Task<bool> IsActiveAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        (await store.GetCredentialAsync(deviceId, cancellationToken))?.IsActive == true;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Device {DeviceId} revoked")]
    private static partial void LogRevoked(ILogger logger, Guid deviceId);
}
