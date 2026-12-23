namespace UniversalPOS.Application.Abstractions.Portal;

/// <summary>The provider asked to look at this business's reports (docs/SPRINT-16.md).</summary>
public sealed record PortalVisit(Guid Id, string Reason, string RequestedBy, DateTimeOffset RequestedAt, DateTimeOffset RequestEndsAt,
    DateTimeOffset? AnsweredAt, bool? Allowed, DateTimeOffset? OpenUntil, DateTimeOffset? EndedAt, string? EndedBy)
{
    public bool IsWaiting(DateTimeOffset now) => AnsweredAt is null && EndedAt is null && RequestEndsAt > now;

    public bool IsOpen(DateTimeOffset now) => Allowed == true && EndedAt is null && OpenUntil > now;
}

/// <summary>One page the provider opened during a visit.</summary>
public sealed record PortalVisitPage(string Page, DateTimeOffset At);

/// <summary>Only the signed-in owner's own business: PostgreSQL checks it on every call.</summary>
public interface IPortalVisits
{
    Task<IReadOnlyList<PortalVisit>> ListAsync(Guid tenantId, int max, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalVisitPage>> PagesAsync(Guid tenantId, int max, CancellationToken cancellationToken = default);

    /// <summary>Allows the provider to look for one hour, or refuses. False when the request is no longer waiting.</summary>
    Task<bool> AnswerAsync(Guid tenantId, Guid userId, Guid visitId, bool allow, CancellationToken cancellationToken = default);

    /// <summary>Closes the records at once.</summary>
    Task<bool> EndAsync(Guid tenantId, Guid userId, Guid visitId, CancellationToken cancellationToken = default);
}
