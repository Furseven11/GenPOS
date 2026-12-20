using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Domain.Tests;

public sealed class CashDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 1, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Branch = Guid.CreateVersion7();
    private static readonly Guid Device = Guid.CreateVersion7();
    private static readonly Guid User = Guid.CreateVersion7();

    private static Money M(decimal v) => new(v);

    private static CashSession Shift(decimal fund = 1000) => new(Guid.CreateVersion7(), Tenant, Branch, Device, 1, User, M(fund), Now);

    private static CashMovement Move(CashSession s, CashMovementKind kind, decimal amount, bool isCash = true, string code = "CASH",
        CashReason? reason = null, string? note = null) =>
        new(Guid.CreateVersion7(), Tenant, Branch, Device, s.Id, User, kind, Guid.CreateVersion7(), "DOC-1", code, code, isCash, M(amount), Now,
            reason, note);

    [Fact]
    public void Expected_cash_is_the_fund_plus_cash_movements_only()
    {
        var s = Shift(1000);
        var moves = new[]
        {
            Move(s, CashMovementKind.Sale, 500),
            Move(s, CashMovementKind.Sale, 300, isCash: false, code: "GCASH"),
            Move(s, CashMovementKind.Sale, 2500, isCash: false, code: "ACCOUNT"),
            Move(s, CashMovementKind.Payment, 1000),
            Move(s, CashMovementKind.Return, -120),
            Move(s, CashMovementKind.SaleVoid, -80),
            Move(s, CashMovementKind.CashIn, 200, reason: CashReason.ChangeFund),
            Move(s, CashMovementKind.CashOut, -1500, reason: CashReason.Pickup),
            Move(s, CashMovementKind.NoSale, 0, note: "Change for a customer"),
        };

        CashSession.Expected(s.StartingFund, moves).ShouldBe(M(1000 + 500 + 1000 - 120 - 80 + 200 - 1500));
    }

    [Fact]
    public void Movement_signs_and_reasons_are_checked()
    {
        var s = Shift();
        Should.Throw<DomainException>(() => Move(s, CashMovementKind.Sale, -1));
        Should.Throw<DomainException>(() => Move(s, CashMovementKind.Return, 10));
        Should.Throw<DomainException>(() => Move(s, CashMovementKind.CashIn, 100));
        Should.Throw<DomainException>(() => Move(s, CashMovementKind.CashOut, -100, reason: CashReason.Expense));
        Should.Throw<DomainException>(() => Move(s, CashMovementKind.CashOut, 100, reason: CashReason.Pickup));
        Should.Throw<DomainException>(() => Move(s, CashMovementKind.NoSale, 0));
        Should.Throw<DomainException>(() => Move(s, CashMovementKind.NoSale, 5, note: "x"));
        Move(s, CashMovementKind.CashOut, -100, reason: CashReason.Expense, note: "Ice for the fish").Amount.ShouldBe(M(-100));
    }

    [Fact]
    public void Closing_short_needs_a_reason_and_the_count_must_add_up()
    {
        var s = Shift(1000);
        var lines = new[] { new CashCountLine(1000, 1), new CashCountLine(500, 1), new CashCountLine(20, 4) };
        Should.Throw<DomainException>(() => s.Close(M(1600), M(1580), lines, null, User, null, Now.AddHours(8)));
        Should.Throw<DomainException>(() => s.Close(M(1600), M(1600), lines, "x", User, null, Now.AddHours(8)));

        s.Close(M(1600), M(1580), lines, "Gave too much change", User, null, Now.AddHours(8));

        s.IsOpen.ShouldBeFalse();
        s.OverShort.ShouldBe(M(-20));
        s.Counts.Count.ShouldBe(3);
        Should.Throw<DomainException>(() => s.Close(M(1600), M(1600), null, null, User, null, Now.AddHours(9)));
    }

    [Fact]
    public void An_exact_count_needs_no_reason_and_a_shift_joins_one_z_only()
    {
        var s = Shift(500);
        Should.Throw<DomainException>(() => s.MarkInZ(Guid.CreateVersion7()));
        s.Close(M(500), M(500), null, null, User, null, Now.AddHours(1));
        s.OverShort.ShouldBe(Money.Zero);
        s.MarkInZ(Guid.CreateVersion7());
        Should.Throw<DomainException>(() => s.MarkInZ(Guid.CreateVersion7()));
    }

    [Fact]
    public void A_z_reading_must_add_up_and_carry_its_counter()
    {
        Reading Z(long? counter, decimal previous, decimal present, decimal net) =>
            new(Guid.CreateVersion7(), Tenant, Branch, Device, ReadingType.Z, "Z-1", counter, null, new DateOnly(2026, 12, 13), Now, Now.AddHours(10),
                1, 10, M(previous), M(present), M(net), M(net), "{}", "text", User, null, Now.AddHours(10));

        Should.Throw<DomainException>(() => Z(null, 0, 100, 100));
        Should.Throw<DomainException>(() => Z(1, 0, 90, 100));
        Z(1, 1000, 1100, 100).PresentGrandTotal.ShouldBe(M(1100));
    }

    [Fact]
    public void Totals_entries_are_numbered_in_order()
    {
        var balance = new TerminalTotalBalance(Guid.CreateVersion7(), Tenant, Device, Now);
        var zero = new TotalsDelta(M(100), Money.Zero, Money.Zero, Money.Zero, M(100), M(89.29m), M(10.71m), Money.Zero, Money.Zero, Money.Zero,
            Money.Zero, 1, 0, 0);
        balance.Apply(Guid.CreateVersion7(), Branch, "SALE", Guid.CreateVersion7(), "1", zero, Now).Sequence.ShouldBe(1);
        balance.Apply(Guid.CreateVersion7(), Branch, "SALE", Guid.CreateVersion7(), "2", zero, Now).Sequence.ShouldBe(2);
    }

    [Fact]
    public void Default_settings_are_valid_and_cash_permissions_are_version_7()
    {
        CashSettings.Default.Validate();
        Should.Throw<DomainException>(() => (CashSettings.Default with { Denominations = [100m, 100m] }).Validate());
        Permissions.CatalogVersion.ShouldBeGreaterThanOrEqualTo(7);
        Permissions.All.Where(p => p.Key.StartsWith("cash.", StringComparison.Ordinal) || p.Key.StartsWith("readings.", StringComparison.Ordinal))
            .ShouldAllBe(p => p.Since == 7);
        SystemRoles.Defaults.Single(r => r.Code == SystemRoles.Cashier).Permissions.ShouldNotContain(Permissions.CashOut);
    }
}
