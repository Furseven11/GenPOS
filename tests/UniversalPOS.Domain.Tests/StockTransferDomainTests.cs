using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Domain.Tests;

public sealed class StockTransferDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 1, 0, 0, TimeSpan.Zero);
    private static readonly Guid From = Guid.CreateVersion7(), To = Guid.CreateVersion7(), Device = Guid.CreateVersion7(), User = Guid.CreateVersion7();

    /// <summary>2 sacks of 25 KG at 50.00 per KG, on the way.</summary>
    private static StockTransfer Sent()
    {
        var t = new StockTransfer(Guid.CreateVersion7(), Guid.CreateVersion7(), From, Device, Now, User);
        t.SetDraft(To, "Main", "Branch 2", null, [new StockTransferLine(Guid.CreateVersion7(), "RICE", "Rice", Guid.CreateVersion7(), "SACK", new Quantity(25), "KG",
            new Quantity(50), Money.Zero)], Now);
        t.MarkSent("TRF-1", new Dictionary<int, Money> { [1] = new(50m) }, Now, User, "Olivia", null);
        return t;
    }

    private static StockTransferEntry Entry(StockTransferEntryType type, decimal qty, bool more = false, int minutes = 1, Guid? reversalOf = null) =>
        new(Guid.CreateVersion7(), type, type is StockTransferEntryType.Receipt or StockTransferEntryType.ReceiptReversal ? To : From, Device, User, null, null,
            more, reversalOf, null, Now.AddMinutes(minutes), qty == 0 ? [] : [new StockTransferEntryLine(1, new Quantity(qty))]);

    [Fact]
    public void Status_follows_what_happened()
    {
        var t = Sent();
        (t.Status, t.ValueOpen.Amount).ShouldBe((StockTransferStatus.OnTheWay, 2500m));

        t.Apply(Entry(StockTransferEntryType.Receipt, 20, more: true), Now);
        t.Status.ShouldBe(StockTransferStatus.PartlyReceived);

        t.Apply(Entry(StockTransferEntryType.Receipt, 25, minutes: 2), Now);
        (t.Status, t.ValueOpen.Amount).ShouldBe((StockTransferStatus.Difference, 250m));

        t.Apply(Entry(StockTransferEntryType.PutBack, 2, minutes: 3), Now);
        t.Apply(Entry(StockTransferEntryType.Loss, 3, minutes: 4), Now);
        (t.Status, t.ValueOpen.Amount, t.ValueLost.Amount).ShouldBe((StockTransferStatus.Completed, 0m, 150m));
        t.Problem.ShouldBe(StockTransferProblem.None);
    }

    [Fact]
    public void Entries_give_the_same_result_in_any_order_and_count_once()
    {
        var first = Entry(StockTransferEntryType.Receipt, 20, more: true);
        var second = Entry(StockTransferEntryType.Receipt, 25, minutes: 2);
        var t = Sent();
        t.Apply(second, Now).ShouldBeTrue();
        t.Apply(first, Now).ShouldBeTrue();
        t.Apply(first, Now).ShouldBeFalse();
        (t.Status, t.Lines[0].Received.Value).ShouldBe((StockTransferStatus.Difference, 45m));
    }

    [Fact]
    public void Two_receipts_of_the_same_goods_are_flagged_until_one_is_taken_back()
    {
        var t = Sent();
        var a = Entry(StockTransferEntryType.Receipt, 50);
        var b = Entry(StockTransferEntryType.Receipt, 50, minutes: 2);
        t.Apply(a, Now);
        Should.Throw<DomainException>(() => t.CheckReceiptReversal(a.Id)); // nothing wrong yet
        t.Apply(b, Now);
        t.Problem.ShouldBe(StockTransferProblem.ReceivedTwice);

        t.CheckReceiptReversal(b.Id);
        t.Apply(Entry(StockTransferEntryType.ReceiptReversal, 50, minutes: 3, reversalOf: b.Id), Now);
        (t.Problem, t.Status).ShouldBe((StockTransferProblem.None, StockTransferStatus.Completed));
    }

    [Fact]
    public void A_receipt_after_a_cancellation_is_flagged()
    {
        var t = Sent();
        t.CheckCancel();
        t.Apply(Entry(StockTransferEntryType.Cancellation, 0), Now);
        (t.Status, t.Problem, t.ValueOpen.Amount).ShouldBe((StockTransferStatus.Cancelled, StockTransferProblem.None, 0m));
        t.Apply(Entry(StockTransferEntryType.Receipt, 50, minutes: 2), Now);
        (t.Status, t.Problem).ShouldBe((StockTransferStatus.Cancelled, StockTransferProblem.ReceivedAfterCancel));
    }

    [Fact]
    public void A_sent_transfer_is_not_edited_and_a_store_does_not_send_to_itself()
    {
        var t = Sent();
        Should.Throw<DomainException>(() => t.SetDraft(To, "Main", "Branch 2", null, [], Now));
        var draft = new StockTransfer(Guid.CreateVersion7(), Guid.CreateVersion7(), From, Device, Now, User);
        Should.Throw<DomainException>(() => draft.SetDraft(From, "Main", "Main", null, [], Now)).Message.ShouldBe("Choose another branch to send to.");
        Should.Throw<DomainException>(() => t.CheckReceipt([new StockTransferEntryLine(1, new Quantity(51))], false)).Message.ShouldContain("still expected");
    }
}
