using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Tests;

public sealed class FingerprintTests : IDisposable
{
    private const string OwnerPin = "135790";
    private const string CashierPin = "975310";

    private readonly TestApp _app = new();
    private Guid _cashierId;

    private FakeStore Store => _app.Store;
    private FakeFingerprintVault Phone => _app.Fingerprint;
    private ICurrentSession Session => _app.Get<ICurrentSession>();
    private SignInHandler SignIn => _app.Get<SignInHandler>();
    private FingerprintHandler Fingerprint => _app.Get<FingerprintHandler>();
    private User Cashier => Store.Users.Single(u => u.Id == _cashierId);

    public void Dispose() => _app.Dispose();

    /// <summary>Owner and a cashier; the cashier has turned fingerprint on and signed out.</summary>
    private async Task SetUpAsync()
    {
        var business = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        _cashierId = await _app.Get<UserManagementHandler>().CreateAsync(new CreateUserCommand("carl", "Carl Cashier", CashierPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
        await SignIn.SignOutAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        (await Fingerprint.TurnOnAsync(CashierPin)).ShouldBeTrue();
        await SignIn.SignOutAsync();
    }

    [Fact]
    public async Task Fingerprint_signs_in_only_the_user_who_turned_it_on()
    {
        await SetUpAsync();

        var session = await Fingerprint.SignInAsync();

        session.ShouldNotBeNull().UserId.ShouldBe(_cashierId);
        session.IsOwner.ShouldBeFalse();
        Session.Current!.UserId.ShouldBe(_cashierId);
        Store.Audit.Last(a => a.Action == "session.signed_in").NewValues.ShouldNotBeNull().ShouldContain("fingerprint");
        Store.Audit.ShouldContain(a => a.Action == "user.fingerprint_turned_on" && a.UserId == _cashierId);
    }

    [Fact]
    public async Task State_names_the_user_and_is_empty_without_a_reader()
    {
        await SetUpAsync();
        var state = await Fingerprint.GetStateAsync();
        state.IsOnFor(_cashierId).ShouldBeTrue();
        state.DisplayName.ShouldBe("Carl Cashier");

        Phone.Support = FingerprintSupport.NotSupported;
        (await Fingerprint.GetStateAsync()).ShouldBe(FingerprintState.None);
    }

    [Fact]
    public async Task Turning_it_on_needs_the_right_pin_and_wrong_ones_count_towards_lockout()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);

        await Should.ThrowAsync<ValidationException>(() => Fingerprint.TurnOnAsync("000999"));
        Store.Users.Single(u => u.Username == "owner").FailedAttempts.ShouldBe(1);
        (await Fingerprint.GetStateAsync()).IsOnFor(_cashierId).ShouldBeTrue();

        for (var i = 0; i < 3; i++)
        {
            await Should.ThrowAsync<ValidationException>(() => Fingerprint.TurnOnAsync("000999"));
        }

        await Should.ThrowAsync<SignInFailedException>(() => Fingerprint.TurnOnAsync("000999"));
        Session.Current.ShouldBeNull();
    }

    [Fact]
    public async Task Another_user_takes_it_over_and_the_first_one_is_out()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        await Fingerprint.TurnOnAsync(OwnerPin);
        await SignIn.SignOutAsync();

        (await Fingerprint.SignInAsync())!.IsOwner.ShouldBeTrue();
        Store.Audit.Last(a => a.Action == "user.fingerprint_turned_on").NewValues!.ShouldContain(_cashierId.ToString());
    }

    [Fact]
    public async Task A_changed_pin_turns_it_off()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await _app.Get<UserManagementHandler>().ChangeOwnPinAsync(new ChangeOwnPinCommand(CashierPin, "864209"));
        await SignIn.SignOutAsync();

        await Should.ThrowAsync<ValidationException>(() => Fingerprint.SignInAsync());
        Session.Current.ShouldBeNull();
        (await Fingerprint.GetStateAsync()).UserId.ShouldBeNull();
    }

    [Fact]
    public async Task A_pin_reset_from_the_portal_turns_it_off()
    {
        await SetUpAsync();
        Cashier.ClearPin();

        await Should.ThrowAsync<ValidationException>(() => Fingerprint.SignInAsync());
        Session.Current.ShouldBeNull();
    }

    [Fact]
    public async Task A_locked_or_disabled_user_stays_out()
    {
        await SetUpAsync();
        for (var i = 0; i < 5; i++)
        {
            await Should.ThrowAsync<SignInFailedException>(() => SignIn.SignInWithPinAsync("carl", "000999"));
        }

        (await Should.ThrowAsync<SignInFailedException>(() => Fingerprint.SignInAsync())).Reason.ShouldBe(SignInFailureReason.LockedOut);
        Cashier.IsLocked.ShouldBeTrue();

        Cashier.Unlock();
        Cashier.Disable(_app.Clock.UtcNow);
        (await Should.ThrowAsync<SignInFailedException>(() => Fingerprint.SignInAsync())).Reason.ShouldBe(SignInFailureReason.Disabled);
        Session.Current.ShouldBeNull();
    }

    [Fact]
    public async Task Closing_the_window_is_not_an_error_and_not_a_wrong_try()
    {
        await SetUpAsync();
        Phone.Fail = FingerprintFailure.Cancelled;

        (await Fingerprint.SignInAsync()).ShouldBeNull();
        Cashier.FailedAttempts.ShouldBe(0);
        (await Fingerprint.GetStateAsync()).IsOnFor(_cashierId).ShouldBeTrue();
    }

    [Fact]
    public async Task A_finger_added_to_the_phone_turns_it_off_but_too_many_tries_does_not()
    {
        await SetUpAsync();
        Phone.Fail = FingerprintFailure.TooManyTries;
        await Should.ThrowAsync<ValidationException>(() => Fingerprint.SignInAsync());
        (await Fingerprint.GetStateAsync()).IsOnFor(_cashierId).ShouldBeTrue();

        Phone.Fail = FingerprintFailure.FingersChanged;
        await Should.ThrowAsync<ValidationException>(() => Fingerprint.SignInAsync());
        (await Fingerprint.GetStateAsync()).UserId.ShouldBeNull();
    }

    [Fact]
    public async Task Unlocks_the_lock_screen_of_the_same_user_only()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await SignIn.LockAsync();
        (await Fingerprint.ResumeAsync()).ShouldBeTrue();
        Session.IsLocked.ShouldBeFalse();
        await SignIn.SignOutAsync();

        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        await SignIn.LockAsync();
        await Should.ThrowAsync<ValidationException>(() => Fingerprint.ResumeAsync());
        Session.IsLocked.ShouldBeTrue();
        Session.Current!.IsOwner.ShouldBeTrue();
    }

    [Fact]
    public async Task Not_turned_on_when_the_screen_locks_while_the_phone_asks()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        Phone.WhileAsking = () => Session.Lock();

        await Should.ThrowAsync<NotSignedInException>(() => Fingerprint.TurnOnAsync(OwnerPin));
        (await Fingerprint.GetStateAsync()).UserId.ShouldBeNull();
    }

    [Fact]
    public async Task Turning_off_leaves_another_users_fingerprint_alone()
    {
        await SetUpAsync();
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        await Fingerprint.TurnOffAsync();
        (await Fingerprint.GetStateAsync()).IsOnFor(_cashierId).ShouldBeTrue();
        await SignIn.SignOutAsync();

        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await Fingerprint.TurnOffAsync();
        (await Fingerprint.GetStateAsync()).UserId.ShouldBeNull();
    }
}
