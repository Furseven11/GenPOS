using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Search;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.EServices;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Tests;

public sealed class SearchTests : IDisposable
{
    private const string OwnerPin = "135790";
    private const string CashierPin = "975310";

    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    private static bool Everything(string permission) => true;

    private static bool Nothing(string permission) => false;

    [Fact]
    public void Places_match_titles_and_everyday_words_in_english_and_tagalog()
    {
        SearchPlaces.Match("printer", Everything).First().Destination.ShouldBe("printersettings");
        SearchPlaces.Match("utang", Everything).First().Destination.ShouldBe("customers");
        SearchPlaces.Match("gcash", Everything).First().Destination.ShouldBe("services");
        SearchPlaces.Match("z reading", Everything).First().Destination.ShouldBe("readings");
        SearchPlaces.Match("PRI", Everything).First().Title.ShouldBe("Price check");
        SearchPlaces.Match("ewallet", Everything).ShouldContain(p => p.Destination == "services");
        SearchPlaces.Match("todays menu", Everything).First().Destination.ShouldBe("todaysmenu");
        SearchPlaces.Match("update", Everything).First().Title.ShouldBe("App updates");
        SearchPlaces.Match("zzzz", Everything).ShouldBeEmpty();
        SearchPlaces.Match("   ", Everything).ShouldBeEmpty();
    }

    [Fact]
    public void Places_need_every_word_and_respect_permissions()
    {
        SearchPlaces.Match("receipt printer", Everything).ShouldHaveSingleItem().Destination.ShouldBe("printersettings");
        SearchPlaces.Match("printer", Nothing).ShouldBeEmpty();
        SearchPlaces.Match("settings", Nothing).ShouldContain(p => p.Destination == "settings");
        SearchPlaces.Match("bir reports", Everything).ShouldContain(p => p.Mode == SearchPlaces.ReportsBirMode);
        SearchPlaces.Match("a", Everything, take: 3).Count.ShouldBe(3);
    }

    [Fact]
    public void Every_place_has_a_title_a_screen_and_no_restricted_receipt_wording()
    {
        foreach (var place in SearchPlaces.All)
        {
            place.Title.ShouldNotBeNullOrWhiteSpace();
            place.Destination.ShouldNotBeNullOrWhiteSpace();
            (place.Title + " " + place.Keywords).ShouldNotContain("invoice", Case.Insensitive);
            (place.Title + " " + place.Keywords).ShouldNotContain("official receipt", Case.Insensitive);
        }
    }

    [Fact]
    public void Services_match_provider_name_code_and_kind()
    {
        EServiceProvider[] providers =
        [
            new("GCASH-IN", "GCash cash-in", ServiceKind.CashIn, "GCASH"),
            new("MERALCO", "MERALCO", ServiceKind.Bills, "BILLS"),
            new("OLD", "Old provider", ServiceKind.Load, "LOAD", Active: false),
        ];

        AppSearchHandler.MatchServices(providers, "gcash").ShouldHaveSingleItem().Code.ShouldBe("GCASH-IN");
        AppSearchHandler.MatchServices(providers, "meral bills").ShouldHaveSingleItem().Code.ShouldBe("MERALCO");
        AppSearchHandler.MatchServices(providers, "old").ShouldBeEmpty();
    }

    [Fact]
    public async Task Owner_finds_screens_products_and_customers_in_one_search()
    {
        var (products, customers) = await SetUpAsync();
        var search = _app.Get<AppSearchHandler>();

        var hits = await search.SearchAsync("cola");
        var product = hits.ShouldHaveSingleItem();
        product.Kind.ShouldBe(SearchHitKind.Product);
        product.Id.ShouldBe(products);
        product.Destination.ShouldBe(AppSearchHandler.ProductScreen);
        product.Detail.ShouldContain("COLA-330");

        var juan = (await search.SearchAsync("juan")).ShouldHaveSingleItem();
        juan.Kind.ShouldBe(SearchHitKind.Customer);
        juan.Id.ShouldBe(customers);

        (await search.SearchAsync("printer")).ShouldContain(h => h.Kind == SearchHitKind.Setting && h.Destination == "printersettings");
        (await search.FindBarcodeAsync("4800016644306")).ShouldNotBeNull().Id.ShouldBe(products);
        (await search.FindBarcodeAsync("cola can")).ShouldBeNull();

        // One letter finds screens only; records start at two.
        (await search.SearchAsync("c")).ShouldAllBe(h => h.Kind == SearchHitKind.Screen || h.Kind == SearchHitKind.Setting);
    }

    [Fact]
    public async Task Cashier_does_not_see_settings_they_cannot_open()
    {
        await SetUpAsync();
        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", CashierPin);
        var search = _app.Get<AppSearchHandler>();

        (await search.SearchAsync("printer")).ShouldNotContain(h => h.Destination == "printersettings");
        (await search.SearchAsync("users")).ShouldNotContain(h => h.Destination == "users");
        (await search.SearchAsync("cola")).ShouldContain(h => h.Kind == SearchHitKind.Product);
    }

    [Fact]
    public async Task Search_needs_a_signed_in_user()
    {
        await Should.ThrowAsync<NotSignedInException>(() => _app.Get<AppSearchHandler>().SearchAsync("cola"));
    }

    private async Task<(Guid Product, Guid Customer)> SetUpAsync()
    {
        var business = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        var signIn = _app.Get<SignInHandler>();
        await signIn.SignInWithPinAsync("owner", OwnerPin);
        await _app.Get<UserManagementHandler>().CreateAsync(new CreateUserCommand("carl", "Carl Cashier", CashierPin, null,
            [business.BranchId], [new RoleAssignmentInput(_app.Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
        var store = _app.Store;
        var product = await _app.Get<ProductManagementHandler>().CreateAsync(new CreateProductCommand("COLA-330", "Cola 330ml can", null,
            ProductType.Stock, store.Units.Single(u => u.Code == "PC").Id, store.TaxCategories.Single(t => t.Code == "VAT").Id, null, null, false,
            "4800016644306", 25m));
        var customer = await _app.Get<CustomerHandler>().AddAsync(new AddCustomerCommand(null, "Juan Dela Cruz", null, null, null));
        return (product, customer);
    }
}
