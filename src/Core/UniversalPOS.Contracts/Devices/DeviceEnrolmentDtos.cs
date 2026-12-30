using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UniversalPOS.Contracts.Devices;

public static class ActivationCodeKinds
{
    /// <summary>Creates a new cloud account (tenant) from a business that was started offline.</summary>
    public const string LinkBusiness = "link-business";

    /// <summary>Adds a device to an existing account's branch.</summary>
    public const string JoinBranch = "join-branch";
}

public static class DeviceProblemTypes
{
    public const string DeviceRevoked = "https://pos.fourseventechnology.com/problems/device-revoked";
    public const string CodeInvalid = "https://pos.fourseventechnology.com/problems/code-invalid";
    public const string CodeExpired = "https://pos.fourseventechnology.com/problems/code-expired";
    public const string TokenInvalid = "https://pos.fourseventechnology.com/problems/token-invalid";
    public const string TokenReuse = "https://pos.fourseventechnology.com/problems/token-reuse";
    public const string SignatureInvalid = "https://pos.fourseventechnology.com/problems/signature-invalid";
    public const string Conflict = "https://pos.fourseventechnology.com/problems/conflict";
    public const string PlanLimit = "https://pos.fourseventechnology.com/problems/plan-limit";
}

/// <param name="HardwareHash">
/// SHA-256 of the machine's own id (never the id itself), so one device can't take the free trial twice. Left out of the JSON
/// when null, because apps before 0.23.0 sign the request without it.
/// </param>
/// <param name="ExpectedBranchId">
/// Set only when a device that already holds a store's records reconnects (0.26.1): the code must be for that same store.
/// Left out of the JSON when null, like the hash.
/// </param>
public sealed record DeviceInfoDto(Guid DeviceId, string DeviceName, string Platform, string AppVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HardwareHash = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ExpectedBranchId = null);

/// <summary>The business records a device sends when linking an offline business, or receives when joining.</summary>
public sealed record BusinessSnapshotDto(
    Guid TenantId,
    string TenantCode,
    string TenantName,
    Guid BusinessProfileId,
    string LegalName,
    string? TradeName,
    string CurrencyCode,
    string TimeZone,
    Guid BranchId,
    string BranchCode,
    string BranchName,
    string? BranchAddress,
    string BranchTimeZone);

/// <param name="ActivationCode">As shown to the owner, with or without dashes.</param>
/// <param name="Business">Required for link-business codes; must be null for join-branch codes.</param>
/// <param name="PublicKey">Base64 SubjectPublicKeyInfo of the device's P-256 key.</param>
/// <param name="Signature">
/// Base64 DER ECDSA-SHA256 signature by the device key over <see cref="DeviceSigning.EnrolmentPayload"/>.
/// </param>
public sealed record EnrolDeviceRequest(
    string ActivationCode,
    DeviceInfoDto Device,
    BusinessSnapshotDto? Business,
    string PublicKey,
    string Signature);

public sealed record TokenResponse(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt);

public sealed record EnrolDeviceResponse(Guid DeviceId, Guid TenantId, Guid BranchId, BusinessSnapshotDto Business, TokenResponse Tokens,
    SignedLicence? Licence = null);

public sealed record TokenNonceRequest(Guid DeviceId);

public sealed record TokenNonceResponse(string Nonce, DateTimeOffset ExpiresAt);

/// <param name="Signature">Base64 DER ECDSA-SHA256 over <see cref="DeviceSigning.RefreshPayload"/>.</param>
public sealed record RefreshTokenRequest(Guid DeviceId, string RefreshToken, string Nonce, string Signature);

/// <summary>A device that is going to another branch of its business (docs/SPRINT-30.md).</summary>
/// <param name="ActivationCode">The device code of the branch it goes to. It is only looked at here; joining uses it up.</param>
/// <param name="Leave">False only asks which branch the code is for. True ends this device's place in its present branch.</param>
public sealed record MoveDeviceRequest(string ActivationCode, bool Leave);

public sealed record MoveDeviceResponse(string BranchCode, string BranchName);

/// <summary>Asks which business and branch a counter code is for, without using it up (docs/SPRINT-45.md).</summary>
public sealed record CheckDeviceCodeRequest(string ActivationCode);

/// <param name="NoRoom">Why the business can't take one more device now; null when it can.</param>
public sealed record CheckDeviceCodeResponse(Guid TenantId, string BusinessName, Guid BranchId, string BranchName, string? NoRoom);

/// <summary>A device that leaves its account: to go to another one, or (<paramref name="Reset"/>) to start as new.</summary>
public sealed record LeaveDeviceRequest(bool Reset);

public sealed record LeaveDeviceResponse(bool Left);

public sealed record DeviceStatusResponse(Guid DeviceId, Guid TenantId, Guid BranchId, string Status, DateTimeOffset ServerTime);

/// <summary>
/// The exact bytes a device signs. Shared by app and server so both build the same string.
/// </summary>
public static class DeviceSigning
{
    public const string Algorithm = "ES256";

    /// <summary>Upper case, dashes and spaces removed.</summary>
    public static string NormalizeCode(string code) =>
        new((code ?? string.Empty).Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>
    /// The whole request (with an empty signature) as JSON, so every field the server acts on is covered by the
    /// signature. Both ends are .NET using these same contracts and options, so the bytes are identical.
    /// </summary>
    public static byte[] EnrolmentPayload(EnrolDeviceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var canonical = request with { ActivationCode = NormalizeCode(request.ActivationCode), Signature = string.Empty };
        return Encoding.UTF8.GetBytes("upos-enrol-v1\n" + JsonSerializer.Serialize(canonical, CanonicalJson));
    }

    private static readonly JsonSerializerOptions CanonicalJson = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    public static byte[] RefreshPayload(Guid deviceId, string nonce) =>
        Encoding.UTF8.GetBytes(string.Join('\n', "upos-refresh-v1", deviceId.ToString("D"), nonce));

    /// <summary>Header carrying the device's signature over <see cref="PushPayload"/> on <c>POST /api/sync/push</c>.</summary>
    public const string PushSignatureHeader = "X-Upos-Signature";

    /// <summary>The running app's version, sent with every sync request. Shown on the portal only; never used for access.</summary>
    public const string AppVersionHeader = "X-Upos-App-Version";

    /// <summary>
    /// What a device signs for a sync batch: the SHA-256 of the exact request body bytes, so nothing in the batch can be
    /// changed on the way without the server noticing (Sprint 10).
    /// </summary>
    public static byte[] PushPayload(ReadOnlySpan<byte> body) =>
        Encoding.UTF8.GetBytes("upos-push-v1\n" + Convert.ToBase64String(global::System.Security.Cryptography.SHA256.HashData(body)));
}
