namespace UniversalPOS.Application.Abstractions.Persistence;

/// <summary>
/// Append-only, hash-chained audit trail. Entries are staged in the current unit of work.
/// </summary>
public interface IAuditLog
{
    Task AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default);
}

/// <param name="Action">What happened, e.g. <c>business.created_offline</c>.</param>
/// <param name="OldValues">JSON of previous values, if any. Never put secrets or full personal data here.</param>
/// <param name="NewValues">JSON of new values, if any.</param>
public sealed record AuditEntry(
    string Action,
    string EntityType,
    Guid EntityId,
    Guid? TenantId = null,
    Guid? BranchId = null,
    Guid? DeviceId = null,
    Guid? UserId = null,
    string? OldValues = null,
    string? NewValues = null);

public interface IAuditChainVerifier
{
    Task<AuditChainVerification> VerifyAsync(CancellationToken cancellationToken = default);
}

/// <param name="FirstBrokenSequence">Sequence number of the first entry whose hash does not match, if any.</param>
public sealed record AuditChainVerification(bool IsValid, long EntriesChecked, long? FirstBrokenSequence, string? Reason);
