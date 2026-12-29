using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.EServices;

namespace UniversalPOS.Domain.Tests;

public sealed class EServicesDomainTests
{
    private static readonly ServiceSettings Defaults = ServiceSettings.Default;

    [Theory]
    [InlineData("GCASH-IN", 1, 10)]
    [InlineData("GCASH-IN", 500, 10)]
    [InlineData("GCASH-IN", 501, 20)]
    [InlineData("GCASH-IN", 1000, 20)]
    [InlineData("GCASH-IN", 1500, 30)]
    [InlineData("MERALCO", 1000, 10)]
    [InlineData("MERALCO", 1001, 15)]
    [InlineData("MERALCO", 2000, 20)]
    [InlineData("GLOBE", 100, 0)]
    public void The_default_fee_table_charges_per_bracket(string provider, decimal amount, decimal fee) =>
        Defaults.FeeFor(Defaults.Provider(provider)!, amount).ShouldBe(fee);

    [Fact]
    public void A_percentage_fee_has_a_minimum_and_a_provider_rule_wins_over_the_kind_rule()
    {
        var s = Defaults with { Fees = [.. Defaults.Fees, new ServiceFeeRule(ServiceKind.BankTransfer, "PESONET", 0, 0, 0, 0, Percent: 1m, Minimum: 25m)] };
        s.Validate();
        s.FeeFor(s.Provider("PESONET")!, 1000m).ShouldBe(25m);
        s.FeeFor(s.Provider("PESONET")!, 5000m).ShouldBe(50m);
        s.FeeFor(s.Provider("INSTAPAY")!, 5000m).ShouldBe(100m);
    }

    [Fact]
    public void Settings_refuse_unknown_wallets_and_duplicate_codes()
    {
        Defaults.Validate();
        Should.Throw<DomainException>(() => (Defaults with { Providers = [new("X", "X", ServiceKind.Load, "NOPE")] }).Validate());
        Should.Throw<DomainException>(() => (Defaults with { Wallets = [.. Defaults.Wallets, new("GCASH", "Again")] }).Validate());
        Should.Throw<DomainException>(() => (Defaults with { Fees = [new ServiceFeeRule(ServiceKind.CashIn, null, -1, 0, 0, 0)] }).Validate());
    }

    [Fact]
    public void A_cash_out_gives_the_amount_less_the_fee_and_adds_to_the_wallet()
    {
        var tx = New("GCASH-OUT", 1000m, 20m, feeDeducted: true);
        tx.Give.Amount.ShouldBe(980m);
        tx.Collect.ShouldBe(Money.Zero);
        tx.PrincipalCash.Amount.ShouldBe(-1000m);
        tx.WalletEffect.Amount.ShouldBe(1000m);
        tx.MaskedAccount.ShouldBe("•••• 4567");
    }

    [Fact]
    public void A_load_takes_the_cost_from_the_wallet_and_a_bill_needs_a_reference()
    {
        var load = New("GLOBE", 100m, 0m, commission: 5m, reference: null);
        load.WalletEffect.Amount.ShouldBe(-95m);
        load.Collect.Amount.ShouldBe(100m);
        Should.Throw<DomainException>(() => New("MERALCO", 100m, 0m, reference: null));
        Should.Throw<DomainException>(() => New("GCASH-OUT", 10m, 10m, feeDeducted: true));
    }

    [Fact]
    public void A_wallet_keeps_its_balance_with_every_line_and_a_void_can_happen_once()
    {
        var wallet = new ServiceWallet(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "gcash", DateTimeOffset.UtcNow);
        wallet.Code.ShouldBe("GCASH");
        var top = wallet.Post(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), ServiceWalletEntryType.TopUp, new Money(500m), "topup", null, null, null,
            DateTimeOffset.UtcNow, null);
        top.BalanceAfter.Amount.ShouldBe(500m);
        Should.Throw<DomainException>(() => wallet.Post(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), ServiceWalletEntryType.Withdraw,
            new Money(10m), "withdraw", null, null, null, DateTimeOffset.UtcNow, null));
        Should.Throw<DomainException>(() => wallet.Post(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), ServiceWalletEntryType.Adjustment,
            new Money(-10m), "reconcile", null, null, null, DateTimeOffset.UtcNow, null));
        wallet.Balance.Amount.ShouldBe(500m);
        wallet.EntryCount.ShouldBe(1);

        var tx = New("GCASH-IN", 100m, 10m);
        tx.Void("Wrong number", Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        Should.Throw<DomainException>(() => tx.Void("Again", Guid.CreateVersion7(), DateTimeOffset.UtcNow));
    }

    private static ServiceTransaction New(string provider, decimal amount, decimal fee, bool feeDeducted = false, decimal commission = 0,
        string? reference = "REF1") =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "SVC-1", Defaults.Provider(provider)!, Guid.CreateVersion7(),
            "protected", ServiceTransaction.Last4("0917-123-4567"), null, new Money(amount), new Money(fee), feeDeducted, new Money(commission),
            reference, fee > 0 ? Guid.CreateVersion7() : null, null, DateTimeOffset.UtcNow, null);

    [Theory]
    [InlineData("Store GoTyme", "STOREGOTYME")]
    [InlineData("gcash", "GCASH-2")]
    [InlineData("₱₱", "SVC")]
    public void A_new_wallet_or_service_gets_a_free_code(string name, string code) =>
        ServiceSettings.NewCode(name, ["GCASH", "MAYA"]).ShouldBe(code);
}
