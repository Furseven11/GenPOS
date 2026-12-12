using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Domain.Devices;

public enum DevicePlatform
{
    Android = 1,
    Windows = 2,
}

/// <summary>A POS device (terminal hardware) registered to one branch of one tenant.</summary>
public sealed class Device : AuditableEntity, IBranchOwned
{
    public Device(
        Guid id,
        Branch branch,
        string deviceName,
        DevicePlatform platform,
        string appVersion,
        DateTimeOffset createdAt,
        Guid? createdBy = null)
        : base(id, createdAt, createdBy)
    {
        ArgumentNullException.ThrowIfNull(branch);
        if (branch.Status != BranchStatus.Active)
        {
            throw new DomainException("A device can only be registered to an active branch.");
        }

        TenantId = branch.TenantId;
        BranchId = branch.Id;
        DeviceName = Guard.Required(deviceName, nameof(deviceName), 100);
        Platform = Enum.IsDefined(platform) ? platform : throw new DomainException("Unknown platform.");
        AppVersion = Guard.Required(appVersion, nameof(appVersion), 32);
        LastSeenAt = createdAt;
    }

    private Device() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public string DeviceName { get; private set; } = null!;

    public DevicePlatform Platform { get; private set; }

    public string AppVersion { get; private set; } = null!;

    public DateTimeOffset LastSeenAt { get; private set; }

    /// <summary>Moves the device to another branch of the <b>same</b> tenant.</summary>
    public void MoveToBranch(Branch branch, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(branch);
        if (branch.TenantId != TenantId)
        {
            throw new DomainException("A device cannot move to a branch of another tenant.");
        }

        if (branch.Status != BranchStatus.Active)
        {
            throw new DomainException("A device can only be assigned to an active branch.");
        }

        BranchId = branch.Id;
        Touch(now);
    }

    public void RecordSeen(string appVersion, DateTimeOffset now)
    {
        AppVersion = Guard.Required(appVersion, nameof(appVersion), 32);
        LastSeenAt = Guard.Utc(now, nameof(now));
    }
}
