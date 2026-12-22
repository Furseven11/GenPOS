using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Devices;
using UniversalPOS.Contracts.Devices;

namespace UniversalPOS.Cloud.Api.Auth;

/// <summary>Claim names in device access tokens.</summary>
public static class DeviceClaims
{
    public const string DeviceId = "device_id";
    public const string TenantId = "tenant_id";
    public const string BranchId = "branch_id";
    public const string TokenKind = "token_kind";
    public const string DeviceTokenKind = "device";
    public const string Issuer = "universalpos-cloud";
    public const string Audience = "universalpos-device";

    public static (Guid DeviceId, Guid TenantId, Guid BranchId)? Read(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.FindFirstValue(TokenKind) == DeviceTokenKind &&
               Guid.TryParse(user.FindFirstValue(DeviceId), out var d) &&
               Guid.TryParse(user.FindFirstValue(TenantId), out var t) &&
               Guid.TryParse(user.FindFirstValue(BranchId), out var b)
            ? (d, t, b)
            : null;
    }
}

/// <summary>
/// The ES256 key that signs device access tokens. Configured as a PEM (PKCS#8 "PRIVATE KEY" or SEC1 "EC PRIVATE KEY")
/// in <c>Auth:DeviceTokens:SigningKeyPem</c> through user-secrets or the environment, never in the repository.
/// </summary>
public sealed class DeviceTokenSigningKey : IDisposable
{
    private readonly ECDsa _ecdsa;

    public DeviceTokenSigningKey(string pem)
    {
        if (string.IsNullOrWhiteSpace(pem))
        {
            throw new InvalidOperationException(
                "Auth:DeviceTokens:SigningKeyPem is not set. Generate one with 'dotnet run -- admin signing-key generate' and store it " +
                "with 'dotnet user-secrets set Auth:DeviceTokens:SigningKeyPem \"...\"' or the Auth__DeviceTokens__SigningKeyPem variable.");
        }

        _ecdsa = ECDsa.Create();
        _ecdsa.ImportFromPem(pem);
        if (_ecdsa.KeySize != 256)
        {
            throw new InvalidOperationException("The device token signing key must be an ECDSA P-256 key.");
        }

        var parameters = _ecdsa.ExportParameters(false);
        var keyId = Convert.ToHexString(SHA256.HashData([.. parameters.Q.X!, .. parameters.Q.Y!]))[..16];
        Key = new ECDsaSecurityKey(_ecdsa) { KeyId = keyId };
        Credentials = new SigningCredentials(Key, SecurityAlgorithms.EcdsaSha256);
    }

    public ECDsaSecurityKey Key { get; }

    public SigningCredentials Credentials { get; }

    public static string GeneratePem()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return key.ExportPkcs8PrivateKeyPem();
    }

    public void Dispose() => _ecdsa.Dispose();
}

/// <summary>Signs licences with the same key; <see cref="LicenceSigning"/> keeps them apart from tokens.</summary>
internal sealed class LicenceSigner(DeviceTokenSigningKey key) : ILicenceSigner
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public SignedLicence Sign(LicencePayload payload)
    {
        var text = JsonSerializer.Serialize(payload, Json);
        return new SignedLicence(text,
            Convert.ToBase64String(key.Key.ECDsa.SignData(LicenceSigning.Bytes(text), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)),
            Convert.ToBase64String(key.Key.ECDsa.ExportSubjectPublicKeyInfo()));
    }
}

internal sealed class JwtAccessTokenIssuer(DeviceTokenSigningKey key, DeviceTokenOptions options, IClock clock) : IAccessTokenIssuer
{
    private readonly JsonWebTokenHandler _handler = new();

    public (string Token, DateTimeOffset ExpiresAt) Issue(Guid deviceId, Guid tenantId, Guid branchId)
    {
        var now = clock.UtcNow;
        var expires = now.AddMinutes(options.AccessTokenMinutes);
        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = DeviceClaims.Issuer,
            Audience = DeviceClaims.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            SigningCredentials = key.Credentials,
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = deviceId.ToString(),
                [JwtRegisteredClaimNames.Jti] = Guid.CreateVersion7().ToString(),
                [DeviceClaims.DeviceId] = deviceId.ToString(),
                [DeviceClaims.TenantId] = tenantId.ToString(),
                [DeviceClaims.BranchId] = branchId.ToString(),
                [DeviceClaims.TokenKind] = DeviceClaims.DeviceTokenKind,
            },
        });
        return (token, expires);
    }
}
