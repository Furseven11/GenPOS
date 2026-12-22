namespace UniversalPOS.Application.Identity;

/// <summary>The signed-in user on this device. Held in memory only; an app restart needs a new sign-in.</summary>
public sealed record SessionInfo(
    Guid UserId,
    string Username,
    string DisplayName,
    Guid TenantId,
    Guid BranchId,
    Guid DeviceId,
    bool IsOwner,
    IReadOnlySet<string> Permissions,
    DateTimeOffset SignedInAt,
    IReadOnlySet<string>? NotInPlan = null)
{
    /// <summary>For showing/hiding buttons only. Commands always re-check in the Application layer.</summary>
    public bool Has(string permission) => NotInPlan?.Contains(permission) != true && (IsOwner || Permissions.Contains(permission));
}

public interface ICurrentSession
{
    SessionInfo? Current { get; }

    bool IsLocked { get; }

    /// <summary>Raised when a user signs in or out, or the session locks or unlocks.</summary>
    event EventHandler? Changed;

    void Start(SessionInfo session);

    /// <summary>The plan changed: buttons of features outside it disappear without a new sign-in.</summary>
    void ApplyPlan(IReadOnlySet<string> notInPlan);

    void Lock();

    void Unlock();

    void End();
}

/// <summary>Thread-safe in-memory session (singleton in the app).</summary>
public sealed class CurrentSession : ICurrentSession
{
    private readonly Lock _gate = new();
    private SessionInfo? _current;
    private bool _locked;

    public SessionInfo? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public bool IsLocked
    {
        get
        {
            lock (_gate)
            {
                return _locked;
            }
        }
    }

    public event EventHandler? Changed;

    public void Start(SessionInfo session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_gate)
        {
            _current = session;
            _locked = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyPlan(IReadOnlySet<string> notInPlan)
    {
        ArgumentNullException.ThrowIfNull(notInPlan);
        lock (_gate)
        {
            if (_current is null || notInPlan.SetEquals(_current.NotInPlan ?? new HashSet<string>()))
            {
                return;
            }

            _current = _current with { NotInPlan = notInPlan };
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Lock() => Set(locked: true);

    public void Unlock() => Set(locked: false);

    public void End()
    {
        lock (_gate)
        {
            _current = null;
            _locked = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Set(bool locked)
    {
        lock (_gate)
        {
            if (_current is null)
            {
                return;
            }

            _locked = locked;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
