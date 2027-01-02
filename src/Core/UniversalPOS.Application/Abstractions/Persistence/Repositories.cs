using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Abstractions.Persistence;

public interface ITenantRepository
{
    Task<bool> AnyAsync(CancellationToken cancellationToken = default);

    Task<Tenant?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    void Add(Tenant tenant);
}

public interface IBusinessProfileRepository
{
    Task<BusinessProfile?> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(BusinessProfile profile);
}

public interface IBranchRepository
{
    Task<Branch?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Branch>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(Branch branch);
}

public interface IDeviceRepository
{
    Task<Device?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<bool> AnyInBranchAsync(Guid branchId, CancellationToken cancellationToken = default);

    void Add(Device device);
}

/// <summary>Device-local key/value settings (current tenant, branch, device...).</summary>
public interface IAppSettingsRepository
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    Task SetAsync(string key, string value, CancellationToken cancellationToken = default);
}

public static class AppSettingKeys
{
    public const string CurrentTenantId = "current.tenant_id";
    public const string CurrentBranchId = "current.branch_id";
    public const string CurrentDeviceId = "current.device_id";

    /// <summary>"true" when this device joined an existing cloud account instead of creating the business.</summary>
    public const string JoinedExistingAccount = "cloud.joined_existing_account";
    public const string CloudLinkedAt = "cloud.linked_at";
    public const string CloudRevokedAt = "cloud.revoked_at";

    /// <summary>The server's reason (a DeviceProblemTypes value) for <see cref="CloudRevokedAt"/>.</summary>
    public const string CloudRevokedReason = "cloud.revoked_reason";
    public const string CloudLastTokenRefreshAt = "cloud.last_token_refresh_at";

    /// <summary>The letter in front of this device's fast order numbers ("A27"), so two devices never call the same number.</summary>
    public const string OrderLetter = "order.letter";

    /// <summary>Self-ordering on the till that receives the orders: on or off and the paired kiosks (JSON, Sprint 19).</summary>
    public const string SelfOrderTill = "selforder.till";

    /// <summary>Set while this device is a kiosk: the till it orders at, its key and the exit PIN's hash (JSON, Sprint 19).</summary>
    public const string KioskSetup = "kiosk.setup";

    /// <summary>The plan as the server signed it last (Sprint 11), and the latest time this device has seen.</summary>
    public const string CloudLicence = "cloud.licence";
    public const string CloudLicenceSeenAt = "cloud.licence_seen_at";

    /// <summary>Set (UTC, ISO 8601) when this device's data was moved to another device with a move file (Sprint 09).
    /// The device is read-only from then on.</summary>
    public const string DeviceMovedAt = "device.moved_at";

    /// <summary>When the last backup file (manual or automatic) was made on this device.</summary>
    public const string BackupLastAt = "backup.last_at";

    /// <summary>When the last automatic backup was made.</summary>
    public const string BackupLastAutomaticAt = "backup.last_automatic_at";

    /// <summary>"true" when daily automatic backups are on.</summary>
    public const string BackupAutomaticEnabled = "backup.automatic_enabled";

    /// <summary>Sync (Sprint 10): last time an upload finished with nothing left to send or every batch accepted.</summary>
    public const string SyncLastSuccessAt = "sync.last_success_at";

    /// <summary>Last time the device tried to upload.</summary>
    public const string SyncLastAttemptAt = "sync.last_attempt_at";

    /// <summary>The last upload error in plain words; empty after a successful upload.</summary>
    public const string SyncLastError = "sync.last_error";

    /// <summary>Hours without a successful upload before the "not synced" warning shows (default 24).</summary>
    public const string SyncWarnAfterHours = "sync.warn_after_hours";

    /// <summary>Sync download (Step 3): the server sequence number of the last master-data change applied here.</summary>
    public const string SyncPullCursor = "sync.pull_cursor";

    /// <summary>The last stock transfer change downloaded (Sprint 13); its own stream, filtered by store.</summary>
    public const string SyncTransferCursor = "sync.transfer_cursor";

    /// <summary>Last downloaded change of the store's own records: serials, quotations, jobs, reservations, installments (Sprint 14).</summary>
    public const string SyncStoreCursor = "sync.store_cursor";

    /// <summary>Downloaded records that could not be applied yet (JSON list, tried again on every download).</summary>
    public const string SyncPullProblems = "sync.pull_problems";

    /// <summary>Shared stock (docs/SPRINT-20.md): when this device last had everything the server knew about the store's stock.</summary>
    public const string StockUpdatedAt = "sync.stock_updated_at";

    /// <summary>When this device last compared its stock with the server's totals.</summary>
    public const string StockCheckedAt = "sync.stock_checked_at";

    /// <summary>JSON of the store's last-piece check as the server last said (docs/SPRINT-21.md).</summary>
    public const string StockRules = "sync.stock_rules";

    /// <summary>How many days before an expiration date the branch wants to know (docs/SPRINT-51.md).</summary>
    public const string StockExpiryDays = "stock.expiry_days";

    /// <summary>The branch's QR orders: the server's rules, what accepted orders hold, and a pause (JSON, docs/SPRINT-48.md).</summary>
    public const string StoreOrders = "store.orders";

    /// <summary>The server's version of the shared e-wallet setup this device last had (docs/SPRINT-31.md); absent while each counter has its own.</summary>
    public const string ServiceSetupVersion = "sync.service_setup_version";

    /// <summary>JSON: this counter's settings as it and the server both had them last, with their version (docs/SPRINT-40.md).</summary>
    public const string CounterSettingsShared = "sync.counter_settings";

    /// <summary>JSON map: the cloud's id of a system role → this device's own role of the same code (Sprint 10 Step 3b).</summary>
    public const string SyncRoleAliases = "sync.role_aliases";

    /// <summary>JSON list of portal PIN resets already carried out on this device.</summary>
    public const string SyncPinResets = "sync.pin_resets";

    /// <summary>The last terminal snapshot queued for upload (without its time), so an unchanged one isn't sent again.</summary>
    public const string SyncTerminalStateSent = "sync.terminal_state_sent";

    /// <summary>How far the audit trail was sent to the owner's Logs page (docs/SPRINT-35.md).</summary>
    public const string SyncDeviceLogSent = "sync.device_log_sent";

    /// <summary>Product pictures from the owner's portal: how far they were fetched and what is still to come (docs/SPRINT-42.md).</summary>
    public const string SyncPictures = "sync.pictures";

    /// <summary>The cloud id of the counter whose numbering this counter continues (restore from the cloud).</summary>
    public const string TerminalContinuedFrom = "terminal.continued_from";
}
