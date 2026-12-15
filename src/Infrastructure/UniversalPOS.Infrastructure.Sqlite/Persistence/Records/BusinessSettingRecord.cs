namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

/// <summary>
/// One version of a tenant setting group (row of <c>business_settings</c>). Append-only: a change adds a new
/// version; the newest version whose <see cref="EffectiveFrom"/> has passed is in force.
/// </summary>
public sealed class BusinessSettingRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Key { get; set; } = null!;
    public string Value { get; set; } = null!;
    public int Version { get; set; }
    public DateTimeOffset EffectiveFrom { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
}
