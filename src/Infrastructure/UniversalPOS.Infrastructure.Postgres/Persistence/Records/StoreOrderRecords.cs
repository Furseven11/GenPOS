using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Records;

/// <summary>How a branch takes QR orders (docs/SPRINT-48.md). Written by the owner portal only. No row = off.</summary>
public sealed class StoreOrderBranchRecord
{
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public bool Enabled { get; set; }
    public bool Listed { get; set; }
    public Guid? CounterId { get; set; }
    public int OpensAt { get; set; }
    public int ClosesAt { get; set; }
    public int HoldMinutes { get; set; }
    public int AnswerMinutes { get; set; }
    public int MaxWaiting { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public long RowVersion { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedBy { get; set; }
}

/// <summary>One printed QR code of a branch. Its code is on paper in the store, so it is no secret of the business; it only must not be guessed.</summary>
public sealed class StoreOrderPosterRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

/// <summary>Which counter has the order of a private link. Never who sent it or what is in it.</summary>
public sealed class StoreOrderLinkRecord
{
    /// <summary>SHA-256 of the link's secret.</summary>
    public string Hash { get; set; } = string.Empty;
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid PosterId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>Stock an accepted order holds. A short note like <see cref="CloudStockHoldRecord"/>, not a stock change.</summary>
public sealed class StoreOrderHoldRecord
{
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid OrderId { get; set; }
    public Guid ProductId { get; set; }
    public BusinessArea Area { get; set; }
    public decimal Quantity { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}
