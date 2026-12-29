using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.Tests;

/// <summary>Serial numbers as the owner types them, and which steps a unit can take on the portal (docs/SPRINT-38.md).</summary>
public sealed class PortalSerialTests
{
    private const string Imei1 = "490154203237518";
    private const string Imei2 = "356938035643809";
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 4, 0, 0, TimeSpan.Zero);
    private readonly Guid _here = Guid.CreateVersion7(), _there = Guid.CreateVersion7(), _product = Guid.CreateVersion7();

    private CloudSerialEntry Known(Guid branch, SerialEntryType type, string serial, string? second = null, int minutesAgo = 60) =>
        new(Guid.CreateVersion7(), branch, branch == _here ? "Main" : "Town", branch, new SerialEntryPayload(Guid.CreateVersion7(), _product, "P", "Phone", serial, second, type, Guid.CreateVersion7(), "Ana",
            Now.AddMinutes(-minutesAgo), null, null, null, null, null, null, null));

    private IReadOnlyList<SerialEntryPayload> Decide(SerialEntryType type, PortalSerialNeeds needs, UnitSerial serial, params CloudSerialEntry[] known) =>
        PortalSerials.Decide(new PortalSerialWrite(_here, [new PortalSerialChange(_product, "P", "Phone", serial, type, needs)]), known, Now);

    [Theory]
    [InlineData("a1\r\n a 2 ,a3;\n\n", SerialTracking.Serial, "A1 A2 A3")]
    [InlineData(Imei1 + "\n" + Imei2, SerialTracking.Imei, Imei1 + " " + Imei2)]
    [InlineData(Imei1 + " / " + Imei2, SerialTracking.DualImei, Imei1 + "|" + Imei2)]
    [InlineData(Imei1 + " " + Imei2, SerialTracking.DualImei, Imei1 + "|" + Imei2)]
    [InlineData(Imei1, SerialTracking.DualImei, Imei1)]
    [InlineData(" \n", SerialTracking.Serial, "")]
    [InlineData(null, SerialTracking.Serial, "")]
    public void Serials_are_read_one_unit_per_row(string? typed, SerialTracking kind, string expected) =>
        string.Join(' ', PortalSerials.Read(typed, kind, "Phone").Select(u => u.Text)).ShouldBe(expected);

    [Theory]
    [InlineData("A1\na1", SerialTracking.Serial, "scanned twice")]
    [InlineData("A1", SerialTracking.Imei, "15 digits")]
    [InlineData(Imei1 + "/" + Imei1, SerialTracking.DualImei, "Both IMEIs are the same")]
    [InlineData(Imei1 + "/" + Imei2 + "/" + Imei1, SerialTracking.DualImei, "more than one serial number")]
    public void Wrong_serials_are_refused(string typed, SerialTracking kind, string why) =>
        Should.Throw<PortalCatalogException>(() => PortalSerials.Read(typed, kind, "Phone")).Message.ShouldContain(why);

    [Fact]
    public void A_unit_comes_in_only_when_no_branch_has_it()
    {
        var unit = new UnitSerial("A1");
        Decide(SerialEntryType.Received, PortalSerialNeeds.NotInStock, unit).Single().Type.ShouldBe(SerialEntryType.Received);
        Should.Throw<PortalCatalogException>(() => Decide(SerialEntryType.Received, PortalSerialNeeds.NotInStock, unit, Known(_here, SerialEntryType.Received, "A1")))
            .Message.ShouldContain("already in stock");
        var other = Known(_there, SerialEntryType.Received, "A1");
        Should.Throw<PortalCatalogException>(() => Decide(SerialEntryType.Received, PortalSerialNeeds.NotInStock, unit, other)).Message.ShouldContain("in stock at Town");
        Decide(SerialEntryType.TransferIn, PortalSerialNeeds.NotInStockHere, unit, other).Count.ShouldBe(1); // its record of leaving may still be on the way
        Decide(SerialEntryType.Received, PortalSerialNeeds.NotInStock, unit, Known(_here, SerialEntryType.Received, "A1"), Known(_here, SerialEntryType.Sold, "A1", null, 30)).Count.ShouldBe(1);
    }

    [Fact]
    public void Either_imei_finds_the_unit_and_a_unit_that_is_not_here_can_not_leave()
    {
        var phone = Known(_here, SerialEntryType.Received, Imei1, Imei2);
        var left = Decide(SerialEntryType.Removed, PortalSerialNeeds.InStockHere, new UnitSerial(Imei2), phone).Single();
        (left.Serial, left.Serial2).ShouldBe((Imei1, Imei2));
        Should.Throw<PortalCatalogException>(() => Decide(SerialEntryType.Removed, PortalSerialNeeds.InStockHere, new UnitSerial("A9"), phone)).Message.ShouldContain("not on this branch's list");
        Should.Throw<PortalCatalogException>(() => Decide(SerialEntryType.Removed, PortalSerialNeeds.InStockHere, new UnitSerial(Imei1), phone,
            Known(_here, SerialEntryType.Sold, Imei1, Imei2, 30)));
    }

    [Fact]
    public void A_unit_sold_meanwhile_stays_sold_and_new_steps_come_after_the_last_one()
    {
        var unit = new UnitSerial("A1");
        Decide(SerialEntryType.TransferBack, PortalSerialNeeds.Away, unit, Known(_here, SerialEntryType.Received, "A1"), Known(_here, SerialEntryType.Sold, "A1", null, 30)).ShouldBeEmpty();
        // A counter whose clock runs ahead: the new step still counts as the last.
        Decide(SerialEntryType.Removed, PortalSerialNeeds.InStockHere, unit, Known(_here, SerialEntryType.Received, "A1", null, -10)).Single().OccurredAt.ShouldBeGreaterThan(Now.AddMinutes(10));
    }
}
