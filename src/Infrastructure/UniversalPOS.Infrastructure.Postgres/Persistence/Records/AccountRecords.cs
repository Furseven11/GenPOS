namespace UniversalPOS.Infrastructure.Postgres.Persistence.Records;

/// <summary><c>platform.plans</c>: what an account gets. Settings on the server, changed with the admin commands.</summary>
public sealed class CloudPlanRecord
{
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public int? MaxStores { get; set; }
    public int? MaxDevices { get; set; }
    public string[] Features { get; set; } = [];
    public int? DurationDays { get; set; }
    public int GraceDays { get; set; }
    public bool IsTrial { get; set; }
}

/// <summary><c>platform.accounts</c>: one subscriber. Has no business until its first device is linked.</summary>
public sealed class CloudAccountRecord
{
    public Guid Id { get; set; }

    /// <summary>"Client 1, client 2": given by the database in order of joining, never changed and never used again.</summary>
    public int ClientNumber { get; set; }
    public string PlanCode { get; set; } = null!;
    public string Status { get; set; } = "Active";
    public Guid? TenantId { get; set; }

    /// <summary>Lower case. Unique, so an email address gets one trial.</summary>
    public string? OwnerEmail { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }

    /// <summary>The <see cref="EndsAt"/> the server owner was last told about, so each end date is reported once.</summary>
    public DateTimeOffset? EndNoticeFor { get; set; }

    /// <summary>What this client bought when it differs from the plan; null = the plan's limit.</summary>
    public int? MaxStores { get; set; }
    public int? MaxDevices { get; set; }
}

/// <summary>
/// <c>platform.support_visits</c>: the provider asked to look at a client's records, and what the client's owner answered
/// (docs/SPRINT-16.md). Rows change only through the database's own functions; <c>platform.visit_open()</c> reads them.
/// </summary>
public sealed class CloudSupportVisitRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Reason { get; set; } = null!;
    public string RequestedBy { get; set; } = null!;
    public DateTimeOffset RequestedAt { get; set; }

    /// <summary>An unanswered request is gone after this.</summary>
    public DateTimeOffset RequestEndsAt { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
    public Guid? AnsweredBy { get; set; }
    public bool? Allowed { get; set; }

    /// <summary>The records close by themselves at this time.</summary>
    public DateTimeOffset? OpenUntil { get; set; }
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>owner, provider or time.</summary>
    public string? EndedBy { get; set; }
}

/// <summary><c>platform.trial_devices</c>: hashed ids of devices that had a trial. No login can read it.</summary>
public sealed class CloudTrialDeviceRecord
{
    public string HardwareHash { get; set; } = null!;
    public Guid AccountId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
}

/// <summary><c>platform.account_modules</c>: a module added to an account on top of its plan, or taken out of it (Sprint 12).</summary>
public sealed class CloudAccountModuleRecord
{
    public Guid AccountId { get; set; }
    public string Module { get; set; } = null!;
    public bool Included { get; set; }

    /// <summary>An added module counts until then; null = no end.</summary>
    public DateTimeOffset? EndsAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary><c>platform.store_modules</c>: the owner's switches per store on the portal. No row = on (Sprint 12).</summary>
public sealed class CloudStoreModuleRecord
{
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public string Module { get; set; } = null!;
    public bool Enabled { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
