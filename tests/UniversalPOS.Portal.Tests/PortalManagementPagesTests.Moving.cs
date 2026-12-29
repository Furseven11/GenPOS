using Microsoft.EntityFrameworkCore;

namespace UniversalPOS.Portal.Tests;

/// <summary>Sprint 30: the owner makes a code that moves a counter to another branch.</summary>
public sealed partial class PortalManagementPagesTests
{
    [Fact]
    public async Task The_owner_makes_a_code_to_move_a_counter_to_another_branch()
    {
        var b = await SignedInAsync();
        var page = await b.Client.GetStringAsync($"/devices/{b.Device}");
        var text = Text(page);
        text.ShouldContain("Move to another branch");
        text.ShouldContain("version 0.37.0 or later"); // the device has 0.34.0
        page.ShouldNotContain($"<option value=\"{b.Main}\"");

        var made = Text(await (await PostAsync(b.Client, $"/devices/{b.Device}", page, new() { ["_handler"] = "move", ["Target"] = b.Branch2.ToString() })).Content.ReadAsStringAsync());
        made.ShouldContain("Code to move Counter 1 to Town branch");

        // Nothing changes until the device uses the code.
        await using var db = factory.OpenAll();
        (await db.Devices.SingleAsync(d => d.Id == b.Device)).BranchId.ShouldBe(b.Main);
        (await db.ActivationCodes.SingleAsync(a => a.TenantId == b.Tenant)).BranchId.ShouldBe(b.Branch2);
    }

    [Fact]
    public async Task A_branch_of_another_business_can_not_be_the_target()
    {
        var b = await SignedInAsync();
        var other = await SignedInAsync();
        var page = await b.Client.GetStringAsync($"/devices/{b.Device}");

        var text = Text(await (await PostAsync(b.Client, $"/devices/{b.Device}", page, new() { ["_handler"] = "move", ["Target"] = other.Main.ToString() })).Content.ReadAsStringAsync());

        text.ShouldNotContain("Single use");
        await using var db = factory.OpenAll();
        (await db.ActivationCodes.AnyAsync(a => a.TenantId == b.Tenant || a.TenantId == other.Tenant)).ShouldBeFalse();
    }
}
