using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Tests;

/// <summary>What is still to pay of each delivery, and what the Delivery report adds up (docs/SPRINT-54.md).</summary>
public class DeliveryReportTests
{
    private static readonly Guid Agri = Guid.CreateVersion7();
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 2, 0, 0, TimeSpan.Zero);

    private static SupplierAccountLine Line(string type, decimal amount, int day, Guid? delivery = null, Guid? reversalOf = null, bool uploaded = false, Guid? id = null, Guid? supplier = null) =>
        new(id ?? Guid.CreateVersion7(), supplier ?? Agri, type, amount, null, delivery, reversalOf, Start.AddDays(day), uploaded);

    private static DeliveryFacts Facts(bool copied, IReadOnlyList<DeliveryHeader> headers, IReadOnlyList<OpenDelivery> open, params SupplierAccountLine[] account) =>
        new(headers, Array.Empty<DeliveryLine>().ToLookup(_ => Guid.Empty), copied, open, account);

    private static DeliveryHeader Header(Guid id, bool fromServer) => new(id, "DLV-1", Start, true, false, null, "Agri", Agri, null, null, fromServer, 0, null, null);

    [Fact]
    public void A_payment_clears_the_oldest_debt_first_and_another_supplier_keeps_its_own()
    {
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7(), c = Guid.CreateVersion7();
        var open = DeliveryDebts.Open(Facts(false, [], [],
            Line("Delivery", 500, 3, b), Line("Delivery", 1000, 2, a), Line("Adjustment", 100, 1), Line("Payment", -1300, 4), Line("Delivery", 70, 1, c, supplier: Guid.CreateVersion7())));
        open.ShouldBe(new Dictionary<Guid, decimal> { [a] = 0, [b] = 300, [c] = 70 }, ignoreOrder: true); // 100 of the payment went to the older adjustment
    }

    [Fact]
    public void What_was_taken_back_does_not_count_and_neither_does_the_line_that_took_it_back()
    {
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7(), payment = Guid.CreateVersion7(), cancelled = Guid.CreateVersion7();
        DeliveryDebts.Open(Facts(false, [], [],
            Line("Delivery", 1000, 1, a, id: cancelled), Line("Delivery", 500, 2, b), Line("Payment", -500, 3, id: payment), Line("PaymentReversal", 500, 4, reversalOf: payment),
            Line("DeliveryReversal", -1000, 5, a, cancelled))).ShouldBe(new Dictionary<Guid, decimal> { [b] = 500 });
    }

    [Fact]
    public void With_the_servers_amounts_only_what_it_does_not_have_yet_is_added()
    {
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7(), here = Guid.CreateVersion7(), payment = Guid.CreateVersion7();
        DeliveryHeader[] headers = [Header(a, true), Header(b, true), Header(here, false)];
        OpenDelivery[] server = [new(a, Agri, Start, 1000, 0), new(b, Agri, Start.AddDays(1), 500, 300)];

        DeliveryDebts.Open(Facts(true, headers, server, Line("Payment", -1200, 2, uploaded: true, id: payment), Line("Delivery", 80, 3, here), Line("Payment", -350, 4)))
            .ShouldBe(new Dictionary<Guid, decimal> { [b] = 0, [here] = 30 }, ignoreOrder: true); // a stays as the server has it

        // The payment of 1,200 is taken back here: the newest it cleared comes back first.
        DeliveryDebts.Open(Facts(true, headers, server, Line("Payment", -1200, 2, uploaded: true, id: payment), Line("PaymentReversal", 1200, 5, reversalOf: payment)))
            .ShouldBe(new Dictionary<Guid, decimal> { [a] = 1000, [b] = 500 }, ignoreOrder: true);
    }

    [Fact]
    public async Task Someone_who_may_not_see_costs_gets_the_items_without_any_amount()
    {
        using var app = new TestApp();
        var business = await app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await app.Get<SignInHandler>().SignInWithPinAsync("owner", "135790");
        var cashier = app.Store.Roles.Single(r => r.Code == SystemRoles.Cashier);
        await app.Get<UserManagementHandler>().CreateAsync(new CreateUserCommand("carl", "Carl", "975310", null, [business.BranchId], [new RoleAssignmentInput(cashier.Id, null)]));
        var id = Guid.CreateVersion7();
        app.Store.Deliveries = new([Header(id, true) with { Total = 500, Owed = 200, DueOn = new(2027, 1, 5) }], new[] { DeliveryLine.Of("Rice", "R", "PC", 10, 10, 50, null) }.ToLookup(_ => id), true, [], []);
        async Task<DeliveryReportView> ViewAsync() => await app.Get<DeliveryReportHandler>().ViewAsync(new(2026, 12, 1), new(2026, 12, 12));

        (await ViewAsync()).Report.Rows.Single().ShouldSatisfyAllConditions(r => (r.Total, r.Owed).ShouldBe((500m, 200m)), r => r.DueOn.ShouldNotBeNull(), r => r.Lines[0].UnitCost.ShouldBe(50));
        await app.Get<RoleManagementHandler>().UpdateAsync(new UpdateRoleCommand(cashier.Id, cashier.Name, [Permissions.ReportsView]));
        await app.Get<SignInHandler>().SignOutAsync();
        await app.Get<SignInHandler>().SignInWithPinAsync("carl", "975310");
        var view = await ViewAsync();
        view.ShowsCost.ShouldBeFalse();
        view.Report.Rows.Single().ShouldSatisfyAllConditions(r => (r.Total, r.Owed, r.DueOn).ShouldBe((0m, null, null)), r => (r.Lines[0].Quantity, r.Lines[0].UnitCost, r.Lines[0].Total).ShouldBe((10m, 0m, 0m)));
        await Should.ThrowAsync<ApprovalRequiredException>(() => app.Get<DeliveryReportHandler>().ExportAsync(new(2026, 12, 1), new(2026, 12, 12), new DeliveryFilter()));
    }

    private static DeliveryRow Row(string number, string? supplier, decimal total, decimal? owed, params string[] items) =>
        new(Guid.CreateVersion7(), number, Start, "Main", "Counter 1", false, supplier, null, "DR " + number, null, total, owed, null,
            [.. items.Select(i => DeliveryLine.Of(i, "S-" + i, "PC", 2, 2, total / 2 / items.Length, null))]);

    [Fact]
    public void The_report_adds_up_what_the_filter_leaves()
    {
        var report = new DeliveryReport([Row("DLV-1", "Agri", 1000, 0, "Rice", "Corn"), Row("DLV-2", "agri", 500, 200, "Rice"), Row("DLV-3", "Bolts", 80, 80, "Nails"), Row("DLV-4", null, 50, null, "Eggs")]);
        (report.Total, report.Paid, report.StillToPay, report.PaidInFull, report.ToPay, report.Suppliers).ShouldBe((1630m, 1300m, 280m, 1, 2, 2));
        report.Rows.Select(r => r.PaidText).ShouldBe(["Paid", "Partly paid", "Not paid", "Not recorded"]);
        report.Only(new DeliveryFilter("AGRI")).Rows.Count.ShouldBe(2);
        report.Only(new DeliveryFilter(Show: DeliveryShow.ToPay)).Total.ShouldBe(580m);
        report.Only(new DeliveryFilter(Show: DeliveryShow.Paid, Words: "rice")).Rows.Single().Number.ShouldBe("DLV-1");
        report.Only(new DeliveryFilter(Words: "dr dlv-3")).Rows.Count.ShouldBe(1);

        // One line per item; the delivery's own amounts once, so that the columns can be added up.
        var lines = report.FileRows(costs: true, branches: true);
        lines.Count.ShouldBe(5);
        lines.ShouldAllBe(l => l.Count == DeliveryReport.FileColumns(true, true).Count);
        lines.Count(l => l[^4] == "1000.00").ShouldBe(1);
        report.FileRows(costs: false, branches: false).ShouldAllBe(l => l.Count == DeliveryReport.FileColumns(false, false).Count && !l.Contains("1000.00"));
    }

    [Fact]
    public void A_line_says_what_was_entered_and_what_one_of_it_cost()
    {
        var sack = DeliveryLine.Of("Rice", "R", "SACK 50 KG", 3, 150, 40.5m, null);
        (sack.Quantity, sack.UnitCost, sack.Total).ShouldBe((3m, 2025m, 6075m));
        DeliveryLine.Of("Rice", "R", "KG", null, 2.5m, 40m, null).Quantity.ShouldBe(2.5m);
    }
}
