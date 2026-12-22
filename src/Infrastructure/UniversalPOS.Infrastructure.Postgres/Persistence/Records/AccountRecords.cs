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
}

/// <summary><c>platform.trial_devices</c>: hashed ids of devices that had a trial. No login can read it.</summary>
public sealed class CloudTrialDeviceRecord
{
    public string HardwareHash { get; set; } = null!;
    public Guid AccountId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
}
