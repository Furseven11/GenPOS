using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.StoreOrders;

/// <summary>How one branch takes QR orders (docs/SPRINT-48.md). Set by the owner on the portal.</summary>
/// <param name="Listed">Customers of the other branches' posters can change to this one.</param>
/// <param name="CounterId">The counter that gets the orders.</param>
/// <param name="OpensAt">Orders from, in minutes after midnight at the branch.</param>
/// <param name="HoldMinutes">How long after the pick-up time accepted items stay held.</param>
/// <param name="AnswerMinutes">An order nobody answered is cancelled after this long.</param>
/// <param name="MaxWaiting">Unanswered orders at one time.</param>
/// <param name="Phone">For customers, on the page's store details and privacy notice.</param>
public sealed record StoreOrderSettings(bool Enabled, bool Listed, Guid? CounterId, int OpensAt, int ClosesAt, int HoldMinutes, int AnswerMinutes, int MaxWaiting,
    string? Phone, string? Email)
{
    public const int MaxPhoneLength = 40;
    public const int MaxEmailLength = 120;
    public const int SlotMinutes = 30;

    public static StoreOrderSettings Default { get; } = new(false, true, null, 7 * 60, 20 * 60, 60, 30, 15, null, null);

    public const int MaxPosterName = 40;

    /// <summary>Where a poster hangs: "Door", "Counter", "Facebook page".</summary>
    public static string PosterName(string? name) => Guard.Required(name, "Where the poster hangs", MaxPosterName);

    /// <summary>The same with clean texts; throws when a value can't be used.</summary>
    public StoreOrderSettings Validate()
    {
        if (OpensAt is < 0 or > 1439 || ClosesAt is < 1 or > 1439 || ClosesAt - OpensAt < 60)
        {
            throw new DomainException("Orders must be taken for at least one hour, and end on the same day.");
        }

        if (HoldMinutes is < 15 or > 240)
        {
            throw new DomainException("Hold items 15 minutes to 4 hours after the pick-up time.");
        }

        if (AnswerMinutes is < 5 or > 120)
        {
            throw new DomainException("Cancel an unanswered order after 5 to 120 minutes.");
        }

        if (MaxWaiting is < 1 or > 50)
        {
            throw new DomainException("Allow 1 to 50 unanswered orders at one time.");
        }

        var phone = Guard.Optional(Phone, "Phone for customers", MaxPhoneLength);
        var email = Guard.Optional(Email, "Email for customers", MaxEmailLength);
        if (email is not null && (!email.Contains('@', StringComparison.Ordinal) || email.Any(char.IsWhiteSpace)))
        {
            throw new DomainException("The email for customers is not complete.");
        }

        if (Enabled && CounterId is null)
        {
            throw new DomainException("Choose the counter that gets the orders.");
        }

        if (Enabled && phone is null && email is null)
        {
            throw new DomainException("Give a phone number or an email. Customers must be able to reach the store about an order.");
        }

        return this with { Phone = phone, Email = email };
    }
}
