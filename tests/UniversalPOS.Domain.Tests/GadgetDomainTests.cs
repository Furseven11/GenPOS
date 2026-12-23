using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Domain.Tests;

public sealed class GadgetDomainTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 2, 0, 0, TimeSpan.Zero);
    private static readonly Guid Device = Guid.CreateVersion7();
    private static readonly Guid Seller = Guid.CreateVersion7();

    private static SerialEntry Entry(SerialEntryType type, int minute, Guid? document = null, string? number = null) =>
        new(Guid.CreateVersion7(), type, Device, Seller, "Ana", Start.AddMinutes(minute), document, number);

    private static SerialUnit Unit() => new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "GPU", "RTX", new UnitSerial("A1", null));

    [Fact]
    public void The_same_steps_give_the_same_unit_in_any_order()
    {
        var sale = Guid.CreateVersion7();
        SerialEntry[] steps = [Entry(SerialEntryType.Received, 0), Entry(SerialEntryType.Sold, 5, sale, "SAL-1"), Entry(SerialEntryType.BackInStock, 9, sale, "SAL-1")];
        foreach (var order in new int[][] { [0, 1, 2], [2, 1, 0], [1, 2, 0] })
        {
            var unit = Unit();
            foreach (var i in order)
            {
                unit.Apply(steps[i]);
                unit.Apply(steps[i]); // the same upload again changes nothing
            }

            unit.State.ShouldBe(SerialState.InStock);
            unit.Entries.Count.ShouldBe(3);
            (unit.NeedsCheck, unit.SoldTwice).ShouldBe((false, false));
        }
    }

    [Fact]
    public void Two_sales_of_one_unit_are_flagged()
    {
        var unit = Unit();
        unit.Apply(Entry(SerialEntryType.Received, 0));
        unit.Apply(Entry(SerialEntryType.Sold, 5, Guid.CreateVersion7(), "SAL-1"));
        unit.Apply(Entry(SerialEntryType.Sold, 6, Guid.CreateVersion7(), "SAL-9"));
        unit.SoldTwice.ShouldBeTrue();
    }

    [Fact]
    public void A_unit_has_the_same_id_on_every_device()
    {
        var branch = Guid.CreateVersion7();
        var product = Guid.CreateVersion7();
        SerialUnit.IdFor(branch, product, "A1").ShouldBe(SerialUnit.IdFor(branch, product, "A1"));
        SerialUnit.IdFor(branch, product, "A1").ShouldNotBe(SerialUnit.IdFor(branch, product, "A2"));
    }

    [Theory]
    [InlineData("490154203237518", true)]
    [InlineData("490154203237519", false)]
    [InlineData("12345", false)]
    public void An_imei_needs_15_digits_and_a_right_check_digit(string imei, bool ok)
    {
        if (ok)
        {
            UnitSerial.Parse(imei, SerialTracking.Imei).First.ShouldBe(imei);
        }
        else
        {
            Should.Throw<DomainException>(() => UnitSerial.Parse(imei, SerialTracking.Imei));
        }
    }

    [Fact]
    public void Warranty_dates_count_from_the_sale()
    {
        var sold = new DateOnly(2026, 12, 23);
        var dates = new WarrantyTerms(30, 12, WarrantyBy.Store).On(sold)!;
        (dates.ReplaceUntil, dates.Until).ShouldBe((new DateOnly(2027, 1, 22), new DateOnly(2027, 12, 23)));
        dates.CoversOn(new DateOnly(2027, 12, 23)).ShouldBeTrue();
        dates.CoversOn(new DateOnly(2027, 12, 24)).ShouldBeFalse();
        dates.Text(sold).ShouldContain("30 days replacement");
        WarrantyTerms.From(null, null, null).ShouldBeNull();
        Should.Throw<DomainException>(() => new WarrantyTerms(-1, 0, WarrantyBy.Store));
    }

    [Fact]
    public void A_lender_can_not_pay_more_than_it_owes()
    {
        var i = new Installment(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Device, Guid.CreateVersion7(), "SAL-1", "Home Credit", 12,
            "AP1", new Money(1000m), null, Start);
        InstallmentEntry Paid(decimal amount, decimal fee) => new(Guid.CreateVersion7(), InstallmentEntryType.Received, Device, Seller, "Ana", Start, new Money(amount),
            new Money(fee), "R", new DateOnly(2026, 12, 2));
        Should.Throw<DomainException>(() => i.Check(Paid(1000.01m, 0m)));
        var part = Paid(600m, 20m);
        i.Check(part);
        i.Apply(part).ShouldBeTrue();
        i.Apply(part).ShouldBeFalse();
        (i.Balance.Amount, i.Fees.Amount).ShouldBe((400m, 20m));
    }
}
