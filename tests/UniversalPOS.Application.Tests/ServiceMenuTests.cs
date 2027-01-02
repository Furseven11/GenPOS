using UniversalPOS.Application.Navigation;
using UniversalPOS.Application.Search;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Tests;

/// <summary>The menu under Manage (docs/SPRINT-25.md): the same tools, in the same order, in every service.</summary>
public sealed class ServiceMenuTests
{
    [Fact]
    public void Every_service_has_the_same_tools_in_the_same_order()
    {
        ServiceMenu.All.Select(s => s.Title).ShouldBe(["Store", "Carinderia", "Fast food & café", "Computers & gadgets", "E-wallet & bills"]);
        foreach (var service in ServiceMenu.All)
        {
            service.Tools.Select(t => t.Tool).ShouldBeInOrder();
            foreach (var tool in new[] { ServiceTool.Products, ServiceTool.Stock, ServiceTool.Reports, ServiceTool.Settings })
            {
                service.Tool(tool).ShouldNotBeNull();
            }
        }

        ServiceTool[] all = [ServiceTool.Products, ServiceTool.Categories, ServiceTool.Receive, ServiceTool.Stock, ServiceTool.Orders, ServiceTool.Sales,
            ServiceTool.Reports, ServiceTool.Settings];
        foreach (var service in new[] { ServiceMenu.Store, ServiceMenu.Carinderia, ServiceMenu.FastFood, ServiceMenu.Gadgets })
        {
            service.Tools.Select(t => t.Tool).ShouldBe(all);
        }

        ServiceMenu.Store.Tool(ServiceTool.Orders)!.Title.ShouldBe("QR orders"); // the app shows it on the counter that gets them
        ServiceMenu.Gadgets.Tool(ServiceTool.Orders)!.Title.ShouldBe("Orders & repairs");
    }

    [Fact]
    public void Every_tool_has_its_own_screen_key()
    {
        var routes = ServiceMenu.All.SelectMany(s => s.Tools.Select(t => t.Route)).ToList();
        routes.ShouldBeUnique();
        foreach (var service in ServiceMenu.All)
        {
            service.Tools.ShouldAllBe(t => ServiceMenu.Find(t.Route)!.Value.Service == service && ServiceMenu.Find(t.Route)!.Value.Tool == t);
        }

        ServiceMenu.Find("sales").ShouldBeNull();
        ServiceMenu.Find(null).ShouldBeNull();
    }

    [Fact]
    public void A_cashier_sees_products_and_orders_but_no_reports_or_settings()
    {
        bool Cashier(string permission) => permission == Permissions.SalesSell;
        ServiceMenu.Carinderia.Tools.Where(t => t.VisibleTo(Cashier)).Select(t => t.Tool).ShouldBe([ServiceTool.Products, ServiceTool.Orders, ServiceTool.Sales]);
        ServiceMenu.Store.Tools.Where(t => t.VisibleTo(Cashier)).Select(t => t.Tool).ShouldBe([ServiceTool.Products, ServiceTool.Orders, ServiceTool.Sales]);
    }

    [Fact]
    public void Example_names_fit_the_service()
    {
        ServiceMenu.Example(BusinessArea.Gadgets, false).ShouldContain("DDR5");
        foreach (var area in new[] { BusinessArea.Carinderia, BusinessArea.FastFood, BusinessArea.Gadgets })
        {
            ServiceMenu.Example(area, true).ShouldNotContain("Canton");
            ServiceMenu.Example(area, false).ShouldNotContain("Canton");
        }
    }

    [Fact]
    public void The_search_box_finds_the_tools_by_their_menu_names()
    {
        SearchPlaces.Match("store stock", _ => true).ShouldContain(p => p.Destination == "store-stock");
        SearchPlaces.Match("gadgets products", _ => true).ShouldContain(p => p.Destination == "gadgets-products");
        SearchPlaces.Match("store reports", _ => false).ShouldNotContain(p => p.Destination == "store-reports");
    }
}
