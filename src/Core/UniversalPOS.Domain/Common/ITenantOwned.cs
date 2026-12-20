namespace UniversalPOS.Domain.Common;

/// <summary>Row belongs to exactly one tenant (business account).</summary>
public interface ITenantOwned
{
    Guid TenantId { get; }
}

/// <summary>Row belongs to exactly one branch (store) of a tenant.</summary>
public interface IBranchOwned : ITenantOwned
{
    Guid BranchId { get; }
}
