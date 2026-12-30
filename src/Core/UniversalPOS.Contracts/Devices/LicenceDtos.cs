using System.Text;

namespace UniversalPOS.Contracts.Devices;

/// <summary>What the server signs for one device: its business's plan and until when (docs/SPRINT-11.md §4).</summary>
/// <param name="Off">Sprint 12: modules taken out of the account. Older apps ignore this and the next two.</param>
/// <param name="StoreOff">Modules switched off for the device's store on the portal.</param>
/// <param name="ModuleEnds">Modules in <paramref name="Features"/> that the account has only until a date.</param>
/// <param name="StoreOn">Sprint 43: modules the owner chose for the device's store on the portal. Older apps ignore this.</param>
public sealed record LicencePayload(
    Guid DeviceId,
    Guid TenantId,
    string PlanCode,
    string PlanName,
    IReadOnlyList<string> Features,
    int? MaxStores,
    int? MaxDevices,
    bool Suspended,
    DateTimeOffset? EndsAt,
    int GraceDays,
    DateTimeOffset IssuedAt,
    IReadOnlyList<string>? Off = null,
    IReadOnlyList<string>? StoreOff = null,
    IReadOnlyDictionary<string, DateTimeOffset>? ModuleEnds = null,
    IReadOnlyList<string>? StoreOn = null);

/// <param name="Payload">JSON of <see cref="LicencePayload"/>, exactly as signed.</param>
/// <param name="Signature">Base64 DER ECDSA-SHA256 over <see cref="LicenceSigning.Bytes"/>.</param>
/// <param name="PublicKey">Base64 SubjectPublicKeyInfo of the server's signing key.</param>
public sealed record SignedLicence(string Payload, string Signature, string PublicKey);

public static class LicenceSigning
{
    /// <summary>The prefix keeps a licence from ever being taken for something else signed with the same key.</summary>
    public static byte[] Bytes(string payload) => Encoding.UTF8.GetBytes("upos-licence-v1\n" + payload);
}
