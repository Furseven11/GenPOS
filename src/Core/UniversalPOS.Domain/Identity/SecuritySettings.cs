using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Identity;

public enum SignInStyle
{
    /// <summary>Tiles with the names of the store's active users, then the PIN pad.</summary>
    UserTiles = 1,

    /// <summary>Type the username, then the PIN (does not show staff names at the counter).</summary>
    Username = 2,
}

/// <summary>
/// Security configuration of a business. Ranges are enforced here so no screen or sync message can store
/// an unsafe value (for example a PIN shorter than the 6 digits required by docs/SECURITY.md).
/// </summary>
public sealed record SecuritySettings
{
    public const int AbsoluteMinPinLength = 6;
    public const int MinPasswordLength = 10;

    public SecuritySettings(
        int maxFailedAttempts = 5,
        int autoLockMinutes = 5,
        int minPinLength = AbsoluteMinPinLength,
        int approvalValidSeconds = 120,
        int revokedGraceHours = 24,
        SignInStyle signInStyle = SignInStyle.UserTiles)
    {
        MaxFailedAttempts = InRange(maxFailedAttempts, 3, 10, "Failed attempts before lockout");
        AutoLockMinutes = InRange(autoLockMinutes, 1, 30, "Auto-lock minutes");
        MinPinLength = InRange(minPinLength, AbsoluteMinPinLength, 12, "Minimum PIN length");
        ApprovalValidSeconds = InRange(approvalValidSeconds, 30, 600, "Approval validity (seconds)");
        RevokedGraceHours = InRange(revokedGraceHours, 1, 168, "Read-only grace after revocation (hours)");
        SignInStyle = Enum.IsDefined(signInStyle) ? signInStyle : throw new DomainException("Unknown sign-in style.");
    }

    public static SecuritySettings Default { get; } = new();

    public int MaxFailedAttempts { get; }

    public int AutoLockMinutes { get; }

    public int MinPinLength { get; }

    public int ApprovalValidSeconds { get; }

    public int RevokedGraceHours { get; }

    public SignInStyle SignInStyle { get; }

    /// <summary>Checks a new PIN before it is hashed. Digits only, length per settings.</summary>
    public void ValidatePin(string? pin)
    {
        if (string.IsNullOrEmpty(pin) || !pin.All(char.IsAsciiDigit))
        {
            throw new DomainException("The PIN must contain digits only.");
        }

        if (pin.Length < MinPinLength || pin.Length > 12)
        {
            throw new DomainException($"The PIN must have {MinPinLength} to 12 digits.");
        }

        if (pin.Distinct().Count() == 1 || IsSequence(pin))
        {
            throw new DomainException("Choose a PIN that is not all the same digit or a simple sequence.");
        }
    }

    /// <summary>Checks a new password before it is hashed.</summary>
    public static void ValidatePassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
        {
            throw new DomainException($"The password must have at least {MinPasswordLength} characters.");
        }

        if (password.Length > 128)
        {
            throw new DomainException("The password must have at most 128 characters.");
        }
    }

    private static bool IsSequence(string pin)
    {
        bool up = true, down = true;
        for (var i = 1; i < pin.Length; i++)
        {
            up &= pin[i] == pin[i - 1] + 1;
            down &= pin[i] == pin[i - 1] - 1;
        }

        return up || down;
    }

    private static int InRange(int value, int min, int max, string name) =>
        value < min || value > max ? throw new DomainException($"{name} must be between {min} and {max}.") : value;
}
