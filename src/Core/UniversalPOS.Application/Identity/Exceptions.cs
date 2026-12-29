namespace UniversalPOS.Application.Identity;

/// <summary>No user is signed in (or the session is locked). The UI shows the sign-in or lock screen.</summary>
public sealed class NotSignedInException : Exception
{
    public NotSignedInException() : base("Please sign in.") { }

    public NotSignedInException(string message) : base(message) { }

    public NotSignedInException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>The signed-in user may not do this. Messages are safe to show.</summary>
public class ForbiddenException : Exception
{
    public ForbiddenException(string permission, string message) : base(message) => Permission = permission;

    public ForbiddenException() : base("You are not allowed to do this.") => Permission = string.Empty;

    public ForbiddenException(string message) : base(message) => Permission = string.Empty;

    public ForbiddenException(string message, Exception innerException) : base(message, innerException) => Permission = string.Empty;

    public string Permission { get; }
}

/// <summary>
/// The user lacks the permission but a manager can approve it. The UI asks for a manager's username and PIN
/// (<see cref="ApprovalService"/>) and retries the command with the approval id.
/// </summary>
public sealed class ApprovalRequiredException : ForbiddenException
{
    public ApprovalRequiredException(string permission)
        : base(permission, "A manager's approval is needed for this.") { }

    public ApprovalRequiredException() { }

    public ApprovalRequiredException(string message, Exception innerException) : base(message, innerException) { }
}

public enum SignInFailureReason
{
    InvalidCredentials = 1,
    LockedOut = 2,
    Disabled = 3,
    NoAccessToStore = 4,
}

public sealed class SignInFailedException : Exception
{
    public SignInFailedException(SignInFailureReason reason) : base(MessageFor(reason)) => Reason = reason;

    public SignInFailedException() : this(SignInFailureReason.InvalidCredentials) { }

    public SignInFailedException(string message) : base(message) => Reason = SignInFailureReason.InvalidCredentials;

    public SignInFailedException(string message, Exception innerException) : base(message, innerException) =>
        Reason = SignInFailureReason.InvalidCredentials;

    public SignInFailureReason Reason { get; }

    private static string MessageFor(SignInFailureReason reason) => reason switch
    {
        SignInFailureReason.LockedOut =>
            "This user is locked after too many wrong attempts. Ask a manager to unlock it.",
        SignInFailureReason.Disabled => "This user is disabled.",
        SignInFailureReason.NoAccessToStore => "This user has no access to this branch.",
        _ => "Wrong username or PIN.",
    };
}
