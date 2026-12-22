namespace UniversalPOS.Application.Abstractions.Devices;

/// <summary>
/// Server side: the account this request works for (Sprint 11). PostgreSQL refuses every row of another account, and all
/// rows while no account is set. It is set from the signed-in device's token or the owner's sign-in, never from what a
/// request asks for. One per DI scope.
/// </summary>
public interface ITenantScope
{
    Guid? TenantId { get; }

    /// <summary>Hash of an activation code a new device typed: lets enrolment read that one code before the account is known.</summary>
    string? CodeHash { get; }

    /// <summary>The signed-up account while it has no business yet: its owner sees only their own account and link codes.</summary>
    Guid? AccountId { get; }

    void Enter(Guid tenantId);

    void EnterAccount(Guid accountId);

    void PresentCode(string codeHash);
}

public sealed class TenantScope : ITenantScope
{
    public Guid? TenantId { get; private set; }

    public string? CodeHash { get; private set; }

    public void Enter(Guid tenantId) =>
        TenantId = tenantId != Guid.Empty ? tenantId : throw new ArgumentException("An account is required.", nameof(tenantId));

    public Guid? AccountId { get; private set; }

    public void EnterAccount(Guid accountId) => AccountId = accountId;

    public void PresentCode(string codeHash) => CodeHash = codeHash;
}
