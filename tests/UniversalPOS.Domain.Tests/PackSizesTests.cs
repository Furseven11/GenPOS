using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Tests;

/// <summary>Several sizes of one pack on a product (docs/SPRINT-53.md).</summary>
public class PackSizesTests
{
    private static readonly UnitWords Kg = new(Guid.CreateVersion7(), "KG", "Kilogram");
    private static readonly UnitWords Sack = new(Guid.CreateVersion7(), "SACK", "Sack");
    private static readonly Guid Made = Guid.CreateVersion7();

    private static PackUnit For(UnitWords chosen, decimal holds, (Guid, decimal)[]? has = null, UnitWords[]? more = null, bool sized = false) =>
        PackSizes.For(chosen, Kg, holds, has ?? [], [Kg, Sack, .. more ?? []], _ => Made, sized);

    [Fact]
    public void The_first_size_is_the_plain_unit_and_the_next_one_gets_its_own()
    {
        For(Sack, 50).ShouldBe(new PackUnit(Sack.Id, "SACK", "Sack", false));
        For(Sack, 25, [(Sack.Id, 50m)]).ShouldBe(new PackUnit(Made, "SACK-25-KG", "SACK 25 KG", true));
        For(Sack, 12.5m, sized: true).ShouldBe(new PackUnit(Made, "SACK-12-5-KG", "SACK 12.5 KG", true));
        For(Kg, 0.5m).ShouldBe(new PackUnit(Made, "PACK-0-5-KG", "PACK 0.5 KG", true));

        var known = new UnitWords(Guid.CreateVersion7(), "SACK-25-KG", "SACK 25 KG");
        For(Sack, 25, [(Sack.Id, 50m)], [known]).ShouldBe(new PackUnit(known.Id, known.Code, known.Name, false)); // another product uses it already
    }

    [Fact]
    public void Sizes_that_make_no_sense_are_refused()
    {
        var known = new UnitWords(Guid.CreateVersion7(), "SACK-25-KG", "SACK 25 KG");
        Should.Throw<DomainException>(() => For(Sack, 50, [(Sack.Id, 50m)])).Message.ShouldBe("The product already has SACK 50 KG.");
        Should.Throw<DomainException>(() => For(Sack, 25, [(known.Id, 25m)], [known])).Message.ShouldBe("The product already has SACK 25 KG.");
        Should.Throw<DomainException>(() => For(known, 30, more: [known])).Message.ShouldStartWith("SACK 25 KG holds 25, not 30.");
        Should.Throw<DomainException>(() => For(Kg, 1)).Message.ShouldContain("counted in already");
        Should.Throw<DomainException>(() => For(Sack, 0));
        Should.Throw<DomainException>(() => For(new UnitWords(Sack.Id, "VERY-LONG-UNIT-CODE", "x"), 25, sized: true)).Message.ShouldContain("too long");
        Should.Throw<DomainException>(() => For(Sack, 25, sized: true, more: [known with { Name = "Small sack" }])).Message.ShouldContain("another unit with the code");
        Should.Throw<DomainException>(() => For(Sack, 25, sized: true, more: [known with { IsActive = false }])).Message.ShouldContain("switched off");
    }

    [Fact]
    public void A_plain_pack_says_its_size_only_beside_another_size()
    {
        var small = new UnitWords(Made, "SACK-25-KG", "SACK 25 KG");
        var all = new[] { Kg, Sack, small }.ToDictionary(u => u.Id);
        string Label(Guid unit, params (Guid, decimal)[] packs) => PackSizes.Label(unit, Kg.Id, packs, all.GetValueOrDefault);

        Label(Sack.Id, (Kg.Id, 1m), (Sack.Id, 50m)).ShouldBe("SACK");
        Label(Sack.Id, (Kg.Id, 1m), (Sack.Id, 50m), (Made, 25m)).ShouldBe("SACK 50 KG");
        Label(Made, (Kg.Id, 1m), (Sack.Id, 50m), (Made, 25m)).ShouldBe("SACK 25 KG");
        Label(Kg.Id, (Kg.Id, 1m), (Sack.Id, 50m), (Made, 25m)).ShouldBe("KG");
        new UnitWords(Made, "SACK-25", "Small sack").Label.ShouldBe("SACK-25"); // the owner's own unit stays as it was
        PackSizes.WithSize("SACK", 50, "KG").ShouldBe("SACK of 50 KG");
        PackSizes.WithSize("SACK 25 KG", 25, "KG").ShouldBe("SACK 25 KG");
    }

    [Theory]
    [InlineData("SACK-25-KG", 25, "SACK 25 KG")]
    [InlineData("sack-12-5-kg", 12.5, "SACK 12.5 KG")]
    [InlineData("PACK-0-5-KG", 0.5, "PACK 0.5 KG")]
    [InlineData("SACK-25-KG", 30, null)]
    [InlineData("SACK-25", 25, null)]
    public void A_file_can_name_a_size(string code, double holds, string? name) => PackSizes.NameFrom(code, (decimal)holds, "KG").ShouldBe(name);
}
