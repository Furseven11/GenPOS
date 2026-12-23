namespace UniversalPOS.Application.Abstractions.Provider;

// The provider portal's view of clients (docs/SPRINT-16.md): service facts only. Sales, stock, customers and staff are not
// here on purpose; looking at a client's reports goes through a support visit that the client's owner allows.

public sealed record ProviderClient(Guid AccountId, int ClientNumber, Guid? TenantId, string? BusinessCode, string? Business, string? OwnerEmail,
    string PlanCode, string PlanName, bool IsTrial, int GraceDays, int? PlanDays, int? PlanMaxStores, int? PlanMaxDevices, int? MaxStores, int? MaxDevices,
    bool Suspended, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? EndsAt, int Stores, int Devices, int Parked,
    DateTimeOffset? LastUploadAt, bool HasOwner, DateTimeOffset? LastSignIn, string? OwnerName, string? Phone)
{
    /// <summary>"0001".</summary>
    public string Number => ClientNumber.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);

    public string Name => Business ?? OwnerEmail ?? "No name yet";

    public int? StoreLimit => MaxStores ?? PlanMaxStores;

    public int? DeviceLimit => MaxDevices ?? PlanMaxDevices;
}

public sealed record ProviderDevice(Guid Id, Guid AccountId, int ClientNumber, string Business, Guid StoreId, string Store, string Name, string Platform,
    string AppVersion, DateTimeOffset? LastUploadAt, int Parked, bool Blocked, DateTimeOffset? BlockedAt);

public sealed record ProviderPlan(string Code, string Name, int? MaxStores, int? MaxDevices, string[] Features, int? DurationDays, int GraceDays,
    bool IsTrial, int Clients);

public sealed record ProviderModule(string Module, bool Included, DateTimeOffset? EndsAt);

/// <summary>Someone who can sign in to the client's own portal.</summary>
public sealed record ProviderOwner(Guid Id, string Email, string Name, bool Authenticator, bool Google, bool Locked, DateTimeOffset? LastSignIn);

/// <summary>A link that still works, or waits to be emailed. <see cref="UserId"/> is null for a first invitation.</summary>
public sealed record ProviderInvite(Guid Id, Guid? UserId, string Email, bool ByEmail, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt,
    DateTimeOffset? SentAt);

public sealed record ProviderVisit(Guid Id, string Reason, string RequestedBy, DateTimeOffset RequestedAt, DateTimeOffset RequestEndsAt,
    DateTimeOffset? AnsweredAt, bool? Allowed, DateTimeOffset? OpenUntil, DateTimeOffset? EndedAt, string? EndedBy)
{
    public bool IsWaiting(DateTimeOffset now) => AnsweredAt is null && EndedAt is null && RequestEndsAt > now;

    public bool IsOpen(DateTimeOffset now) => Allowed == true && EndedAt is null && OpenUntil > now;
}

public sealed record ProviderActivity(long Id, string Action, string Detail, DateTimeOffset At);

/// <summary>
/// Something that went wrong and the client it happened to (Sprint 17). Never the message of an error or anything out of a record.
/// </summary>
/// <param name="Kind">upload, portal, cloud, email, locked or quiet.</param>
/// <param name="AccountId">Null when nobody was signed in.</param>
/// <param name="What">The kind of record, or the page's route.</param>
/// <param name="Reason">A short code (upload) or the kind of error.</param>
public sealed record ProviderProblem(string Kind, Guid? AccountId, int? ClientNumber, string? Business, string? Device, string What, string Reason,
    int Count, DateTimeOffset At);

/// <summary>A feature that is off for every client now.</summary>
public sealed record StoppedFeature(string Module, DateTimeOffset StoppedAt);

/// <summary>The provider's own notes about a client.</summary>
public sealed record ProviderNotes(string BusinessName, string OwnerName, string Phone, string Note)
{
    public static readonly ProviderNotes Empty = new(string.Empty, string.Empty, string.Empty, string.Empty);
}

/// <summary>What a client bought. A null limit means the plan's.</summary>
public sealed record ProviderService(string PlanCode, DateTimeOffset? EndsAt, int? MaxStores, int? MaxDevices);

/// <summary>Each method is one database function that returns or changes exactly this (<c>ProviderFunctions</c>).</summary>
public interface IProviderStore
{
    Task<IReadOnlyList<ProviderClient>> ClientsAsync(CancellationToken cancellationToken = default);

    Task<ProviderClient?> ClientAsync(Guid accountId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProviderDevice>> DevicesAsync(Guid? accountId = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProviderPlan>> PlansAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProviderModule>> ModulesAsync(Guid accountId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProviderOwner>> OwnersAsync(Guid accountId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProviderInvite>> InvitesAsync(Guid accountId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProviderVisit>> VisitsAsync(Guid accountId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProviderActivity>> ActivityAsync(string? clientNumber, int max, CancellationToken cancellationToken = default);

    /// <summary>What the server knows went wrong: set-aside uploads, failed pages, links that can't be emailed, locked sign-ins.</summary>
    Task<IReadOnlyList<ProviderProblem>> ProblemsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StoppedFeature>> StoppedFeaturesAsync(CancellationToken cancellationToken = default);

    /// <summary>False when it already was that way.</summary>
    Task<bool> SetFeatureStoppedAsync(string module, bool stopped, CancellationToken cancellationToken = default);

    Task<ProviderNotes> NotesAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>Runs the changes and their audit lines in one transaction: no change without its line in the log.</summary>
    Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default);

    /// <summary>The new client's number, or null when the email address is already used.</summary>
    Task<int?> AddClientAsync(Guid accountId, string email, ProviderService service, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task SaveNotesAsync(Guid accountId, ProviderNotes notes, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<bool> SetServiceAsync(Guid accountId, ProviderService service, CancellationToken cancellationToken = default);

    Task<bool> SetSuspendedAsync(Guid accountId, bool suspended, CancellationToken cancellationToken = default);

    /// <param name="included">Null puts the module back to what the plan has.</param>
    Task SetModuleAsync(Guid accountId, string module, bool? included, DateTimeOffset? endsAt, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<bool> BlockDeviceAsync(Guid deviceId, string reason, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<bool> InviteNewOwnerAsync(Guid id, Guid accountId, string name, string codeHash, CancellationToken cancellationToken = default);

    Task<bool> EmailOwnerLinkAsync(Guid id, Guid accountId, Guid? userId, CancellationToken cancellationToken = default);

    /// <summary>asked, open, no_records or no_reason.</summary>
    Task<string> RequestVisitAsync(Guid id, Guid accountId, string by, string reason, CancellationToken cancellationToken = default);

    Task<bool> EndVisitAsync(Guid accountId, CancellationToken cancellationToken = default);

    Task AuditAsync(Guid? tenantId, Guid userId, string action, string detail, CancellationToken cancellationToken = default);
}
