using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Expenses;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Expenses;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure;
using UniversalPOS.Infrastructure.Sqlite;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Security;

namespace UniversalPOS.SampleStore;

/// <param name="Step">What is being made, in words for the screen.</param>
/// <param name="Done">0 to 1.</param>
public sealed record SampleProgress(string Step, double Done);

public sealed record SampleStoreResult(string BusinessName, int Products, int Customers, decimal Utang, int Sales);

/// <summary>
/// Fills an empty Beta app with a made-up store (docs/BETA.md): products with stock, customers with utang, suppliers, staff and
/// a month of sales. Everything goes through the same handlers as a person using the app, so numbers, stock, balances, readings
/// and the upload queue add up as in a real store. It has its own services and clock: the running app never sees a changed time.
/// </summary>
public static class SampleStoreBuilder
{
    public const string BusinessName = "Tindahan ni Beta (sample)";
    public const string OwnerUsername = "owner";
    public const string ManagerUsername = "manager";
    public const string CashierUsername = "cashier";

    /// <summary>The same for the three sample people. It protects made-up data only.</summary>
    public const string Pin = "246810";
    public const string Password = "beta-sample-store";

    public const int DaysOfSales = 30;
    private const int DaysBeforeSales = 15;
    private const decimal StartingFund = 2000m;
    private static readonly TimeSpan Manila = TimeSpan.FromHours(8);

    /// <param name="database">The app's own database, already opened once and still without a business.</param>
    /// <param name="now">The present; the sample month ends the day before.</param>
    public static async Task<SampleStoreResult> BuildAsync(SqliteDatabaseOptions database, ILocalKeyStore keys, string deviceName,
        DevicePlatform platform, string appVersion, DateTimeOffset now, IProgress<SampleProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(keys);

        // Made next to the app's database and copied in whole at the end: a phone that stops the app halfway leaves the app
        // still empty, never with half a store.
        var workPath = database.DatabasePath + ".sample";
        DeleteWorkFiles(workPath);
        try
        {
            var clock = new SampleClock();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IClock>(clock);
            services.AddSingleton(keys);
            services.AddUniversalPosSqlite(new SqliteDatabaseOptions { DatabasePath = workPath, PhotosDirectory = database.PhotosDirectory });
            services.AddUniversalPosSecurity();
            services.AddUniversalPosApplication();
            await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            await provider.GetRequiredService<DatabaseInitializer>().InitializeAsync(cancellationToken);
            var result = await new Run(provider, clock, now, progress, cancellationToken).BuildAsync(deviceName, platform, appVersion);
            progress?.Report(new SampleProgress("Finishing", 0.99));
            await CopyIntoAppAsync(provider.GetRequiredService<LocalConnectionStringProvider>().ConnectionString, database, cancellationToken);
            return result;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteWorkFiles(workPath);
        }
    }

    /// <summary>SQLite's own copy: one transaction, so the app has either nothing or the whole store. Never over a real business.</summary>
    private static async Task CopyIntoAppAsync(string sampleConnection, SqliteDatabaseOptions database, CancellationToken ct)
    {
        await using var from = new SqliteConnection(sampleConnection);
        await from.OpenAsync(ct);
        await using var to = new SqliteConnection(new SqliteConnectionStringBuilder(sampleConnection) { DataSource = database.DatabasePath }.ToString());
        await to.OpenAsync(ct);
        await using (var check = to.CreateCommand())
        {
            check.CommandText = "SELECT count(*) FROM tenants";
            if (Convert.ToInt64(await check.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) > 0)
            {
                throw new ValidationException("This app already has a store. The sample store is only for a new, empty Beta app.");
            }
        }

        from.BackupDatabase(to);
    }

    private static void DeleteWorkFiles(string path)
    {
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
        {
            File.Delete(file);
        }
    }

    private sealed class SampleClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; }
    }

    private sealed record Item(Guid Id, Guid UnitId, string Sku, decimal Price, bool ByWeight, string UsedIn);

    private sealed class Run(ServiceProvider provider, SampleClock clock, DateTimeOffset now, IProgress<SampleProgress>? progress, CancellationToken ct)
    {
        // Always the same store, so two testers see the same numbers.
        private readonly Random _random = new(2026);
        private readonly DateOnly _today = DateOnly.FromDateTime(now.ToOffset(Manila).DateTime);
        private readonly Dictionary<Guid, decimal> _onHand = [];
        private readonly Dictionary<string, SessionInfo> _people = [];
        private List<Item> _goods = [];
        private List<Item> _quick = [];
        private List<Item> _ulam = [];
        private List<Item> _cafe = [];
        private readonly List<Guid> _suppliers = [];
        private int _sales;

        public async Task<SampleStoreResult> BuildAsync(string deviceName, DevicePlatform platform, string appVersion)
        {
            var opened = _today.AddDays(-DaysOfSales - DaysBeforeSales);
            At(opened, 8);
            Report("Creating the store and its staff", 0.01);
            await UseAsync<CreateLocalBusinessHandler>(h => h.HandleAsync(new CreateLocalBusinessCommand(
                "BETA-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(), BusinessName, null, "MAIN", "Beta Main Store", "Barangay Sample, Philippines",
                deviceName, platform, appVersion, new FirstUserInput(OwnerUsername, "Beta Owner", Pin, Password)), ct));
            await StaffAsync();
            await ModulesAsync();

            Report("Adding products and stock", 0.04);
            await ProductsAsync();

            Report("Adding customers, utang and suppliers", 0.2);
            await PeopleAsync();

            for (var i = DaysOfSales; i >= 1; i--)
            {
                Report($"Selling: day {DaysOfSales - i + 1} of {DaysOfSales}", 0.25 + (0.73 * (DaysOfSales - i) / DaysOfSales));
                await DayAsync(_today.AddDays(-i), i);
            }

            await OrdersAsync();
            As(OwnerUsername);
            await CafeChoicesAsync();
            var utang = await UseAsync<CustomerHandler, ReceivablesSummary>(h => h.SummaryAsync(cancellationToken: ct));
            var customers = Records("customers.csv").Count;
            return new SampleStoreResult(BusinessName, _goods.Count + _ulam.Count + _cafe.Count, customers, utang.TotalOwed, _sales);
        }

        private async Task StaffAsync()
        {
            await SignInAsync(OwnerUsername);
            var branch = _people[OwnerUsername].BranchId;
            var roles = await UseAsync<IRoleRepository, IReadOnlyList<Role>>(r => r.ListAsync(_people[OwnerUsername].TenantId, ct));
            foreach (var (username, name, role) in new[] { (ManagerUsername, "Mara Manager", SystemRoles.Manager), (CashierUsername, "Carlo Cashier", SystemRoles.Cashier) })
            {
                var roleId = roles.Single(r => r.Code == role).Id;
                await UseAsync<UserManagementHandler>(h => h.CreateAsync(new CreateUserCommand(username, name, Pin, null, [branch],
                    [new RoleAssignmentInput(roleId, branch)]), ct));
            }

            await SignInAsync(ManagerUsername);
            await SignInAsync(CashierUsername);
            As(OwnerUsername);
        }

        private Task ModulesAsync() => UseAsync<StoreModulesHandler>(h =>
            h.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(Store: true, Food: true, FastFood: true, EServices: true, Gadgets: true)), ct));

        private async Task ProductsAsync()
        {
            var csv = Text("products.csv");
            var catalog = await UseAsync<CatalogCsvHandler, CatalogImportSummary>(h => h.ImportAsync(csv, cancellationToken: ct));
            Check(catalog.Errors);
            var stock = await UseAsync<StockCsvImporter, StockCsvSummary>(h => h.ImportAsync(csv, cancellationToken: ct));
            Check(stock.Errors);

            var tenant = _people[OwnerUsername].TenantId;
            var products = (await UseAsync<IProductRepository, IReadOnlyList<Domain.Catalog.Product>>(r => r.ListAllAsync(tenant, ct))).ToDictionary(p => p.Sku);
            var items = new List<Item>();
            foreach (var row in Records("products.csv"))
            {
                var product = products[row["sku"]];
                if (row["name"].Length > 0)
                {
                    items.Add(new Item(product.Id, product.BaseUnitId, product.Sku, Number(row["price"]), row["unit"] is "KG" or "M", row["used_in"]));
                }

                if (row["opening_qty"].Length > 0)
                {
                    _onHand[product.Id] = Number(row["opening_qty"]) * Number(row["qty_in_base"]);
                }
            }

            _goods = [.. items.Where(i => i.UsedIn is "store" or "gadgets")];
            _ulam = [.. items.Where(i => i.UsedIn == "carinderia")];
            _cafe = [.. items.Where(i => i.UsedIn == "fastfood")];
            string[] everyday = ["RICE", "NOOD", "COFF", "SOFT", "CFSH", "SOYV", "SEAS", "OILS", "EGGS", "DETR", "SHAM", "CIGS", "BISC", "WATR"];
            _quick = [.. _goods.Where(i => everyday.Contains(i.Sku.Split('-')[0]))];

            // Buying ten sacks or more of rice is cheaper.
            var sack = (await UseAsync<IUnitRepository, IReadOnlyList<Domain.Catalog.UnitOfMeasure>>(r => r.ListAsync(tenant, ct))).Single(u => u.Code == "SACK").Id;
            foreach (var rice in _goods.Where(i => i.Sku.StartsWith("RICE-", StringComparison.Ordinal)).Take(3))
            {
                await UseAsync<ProductSalesSetupHandler>(h => h.SetPriceBreaksAsync(new SetPriceBreaksCommand(rice.Id, sack,
                    [new PriceBreakInput(10, decimal.Round(rice.Price * 25 * 0.93m, 0))]), ct));
            }

            await UseAsync<FoodHandler>(h => h.SaveSettingsAsync(new SaveFoodSettingsCommand(new FoodSettings(true, OrderType.DineIn, null, [])), ct));
            await UseAsync<FastFoodHandler>(h => h.SaveSettingsAsync(new SaveFastFoodCommand(new FastFoodSettings(
            [
                new FastCategory(Guid.CreateVersion7(), "Meals", [.. _cafe.Take(6).Select(i => i.Id)]),
                new FastCategory(Guid.CreateVersion7(), "Drinks", [.. _cafe.Skip(6).Select(i => i.Id)]),
            ], [])), ct));
        }

        /// <summary>Sizes, a meal and changes for the café menu, so the choices of a kiosk order (docs/SPRINT-19.md) can be tried.</summary>
        private async Task CafeChoicesAsync()
        {
            Item Cafe(string sku) => _cafe.Single(i => i.Sku == sku);
            Guid[] burgers = [Cafe("CAFE-01").Id, Cafe("CAFE-02").Id, Cafe("CAFE-03").Id];
            var (fries, coffee, tea) = (Cafe("CAFE-04"), Cafe("CAFE-07"), Cafe("CAFE-12"));
            await UseAsync<FastFoodHandler>(h => h.SaveSizesAsync(new SaveSizesCommand(Cafe("CAFE-10").Id, [new("Medium", 75), new("Large", 90)]), ct));
            await UseAsync<FoodHandler>(async h => await h.SaveSettingsAsync(new SaveFoodSettingsCommand((await h.GetSettingsAsync(ct)) with
            {
                AddOnGroups =
                [
                    new AddOnGroup(Guid.CreateVersion7(), "Changes", 0, 3, [new("No onion"), new("No mayo"), new("More fries", fries.Id, 35)], burgers, []),
                    new AddOnGroup(Guid.CreateVersion7(), "Sugar", 1, 1, [new("Regular sugar"), new("Less sugar"), new("No sugar")], [Cafe("CAFE-10").Id, Cafe("CAFE-11").Id], []),
                ],
            }), ct));
            await UseAsync<FastFoodHandler>(async h => await h.SaveSettingsAsync(new SaveFastFoodCommand((await h.GetSettingsAsync(ct)) with
            {
                Meals =
                [
                    new MealOffer(Guid.CreateVersion7(), "Burger meal", burgers, [],
                    [
                        new MealPart(Guid.CreateVersion7(), "Side", [new MealChoice(fries.Id, fries.UnitId, 40)]),
                        new MealPart(Guid.CreateVersion7(), "Drink", [new MealChoice(tea.Id, tea.UnitId, 25), new MealChoice(coffee.Id, coffee.UnitId, 50)]),
                    ]),
                ],
            }), ct));
        }

        /// <summary>Drinks the food services sell too: their own stock, moved over from the store, and their own price (docs/SPRINT-39.md).</summary>
        private async Task SharedDrinksAsync()
        {
            var drinks = _goods.Where(i => i.Sku is "SOFT-01" or "SOFT-04" or "SOFT-06" or "WATR-01" && _onHand.GetValueOrDefault(i.Id) >= 48).ToList();
            foreach (var (service, quantity, extra) in new[] { (BusinessArea.Carinderia, 24, 4m), (BusinessArea.FastFood, 12, 7m) })
            {
                await UseAsync<ProductManagementHandler>(h => h.AddToAreaAsync(new AddToAreaCommand([.. drinks.Select(d => d.Id)], service), ct));
                await UseAsync<InventoryHandler>(h => h.SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.ServiceTransfer, null, null, null, null,
                    [.. drinks.Select(d => new StockLineInput(d.Id, d.UnitId, quantity))], Post: true, Area: BusinessArea.Store, ToArea: service), ct));
                foreach (var drink in drinks)
                {
                    Take(drink, quantity);
                    await UseAsync<PriceManagementHandler>(h => h.SetPriceAsync(new SetPriceCommand(drink.Id, drink.UnitId, drink.Price + extra, Service: service), ct));
                }
            }
        }

        private async Task PeopleAsync()
        {
            var customers = await UseAsync<CustomerCsvImporter, CustomerImportSummary>(h => h.ImportAsync(Text("customers.csv"), cancellationToken: ct));
            if (customers.HasErrors)
            {
                throw new InvalidOperationException("Sample customers: " + customers.Errors[0]);
            }

            foreach (var (name, person, terms) in new (string, string, int?)[]
                     {
                         ("Sample Grocery Distributor", "Ms. Ana", 30), ("Sample Rice Mill", "Mang Pedro", 15), ("Sample Feeds Supply", "Mr. Cruz", 30),
                         ("Sample Beverage Depot", "Kuya Dan", 7), ("Sample Household Trading", "Ms. Bea", 30), ("Sample Pharma Wholesale", "Ms. Liza", 15),
                         ("Sample Farm Inputs", "Mr. Santos", 30), ("Sample Egg Dealer", "Aling Fe", null),
                     })
            {
                _suppliers.Add(await UseAsync<SupplierHandler, Guid>(h => h.AddAsync(new AddSupplierCommand(null,
                    new SupplierInput(name, person, "0900 111 0000", "Sample City", null, terms, "Made-up supplier")), ct)));
            }
        }

        private async Task DayAsync(DateOnly day, int daysAgo)
        {
            As(ManagerUsername);
            At(day, 6, 30);
            if (daysAgo % 3 == 0)
            {
                await DeliveryAsync(daysAgo / 3 % _suppliers.Count);
            }

            At(day, 7);
            As(CashierUsername);
            await UseAsync<ShiftHandler>(h => h.OpenAsync(new OpenShiftCommand(StartingFund), ct));

            var count = 8 + _random.Next(4) + (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 4 : 0);
            CompleteSaleResult? last = null;
            for (var n = 0; n < count; n++)
            {
                At(day, 7, 10 + (n * 700 / count) + _random.Next(20));
                last = await SellGoodsAsync(n % 5 == 4 ? "GCASH" : "CASH") ?? last;
            }

            At(day, 19, 20);
            await SellMenuAsync(_ulam, new CartInput(PriceMode.Auto, [], OrderType: OrderType.DineIn));
            At(day, 19, 25);
            await SellMenuAsync(_cafe, new CartInput(PriceMode.Auto, [], OrderType: OrderType.TakeOut, FastFood: true));

            As(OwnerUsername);
            At(day, 19, 30);
            await ChargeAsync();
            At(day, 19, 40);
            await CollectAsync();
            At(day, 19, 45);
            await UnusualAsync(day, daysAgo, last);

            As(ManagerUsername);
            At(day, 20);
            var expected = (await UseAsync<ShiftHandler, ShiftStatus>(h => h.GetStatusAsync(ct))).Open!.Expected;
            var difference = daysAgo % 9 == 0 ? -20m : daysAgo % 13 == 0 ? 5m : 0m;
            await UseAsync<ShiftHandler>(h => h.CloseAsync(new CloseShiftCommand(new CountInput(null, expected + difference), difference == 0 ? null : "Wrong change"),
                PaperWidth.Mm80, ct));
            At(day, 20, 15);
            await UseAsync<ReadingHandler>(h => h.TakeZAsync(PaperWidth.Mm80, cancellationToken: ct));
        }

        /// <summary>What does not happen every day: expenses, a void, a return, damaged items and supplier payments.</summary>
        private async Task UnusualAsync(DateOnly day, int daysAgo, CompleteSaleResult? last)
        {
            if (daysAgo == 28)
            {
                await ExpenseAsync("RENT", "Store rent", 8000m, ExpensePaidFrom.Outside);
            }

            if (daysAgo == 20)
            {
                await ExpenseAsync("UTILITIES", "Electric bill", 4350.75m, ExpensePaidFrom.Outside);
            }

            if (daysAgo is 24 or 9)
            {
                await ExpenseAsync("SALARIES", "Helper, 15 days", 6000m, ExpensePaidFrom.Outside);
            }

            if (day.DayOfWeek == DayOfWeek.Friday)
            {
                await ExpenseAsync("TRANSPORT", "Tricycle for deliveries", 120m, ExpensePaidFrom.Drawer);
            }

            if (daysAgo == 17 && last is not null)
            {
                await UseAsync<CheckoutHandler>(h => h.VoidAsync(new VoidSaleCommand(last.SaleId, "Customer changed their mind"), ct));
            }

            if (daysAgo == 11 && last is not null)
            {
                await UseAsync<ReturnHandler>(h => h.ReturnAsync(new ReturnSaleCommand(last.SaleId, [new ReturnLineInput(1, 1m)], "CASH", "Wrong item bought"), ct));
            }

            if (daysAgo == 2)
            {
                await SharedDrinksAsync();
            }

            if (daysAgo is 22 or 6)
            {
                var item = Stocked(_goods).First(i => !i.ByWeight);
                await UseAsync<InventoryHandler>(h => h.SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Adjustment, null, null,
                    daysAgo == 22 ? AdjustmentReason.Damage : AdjustmentReason.Expired, "Sample adjustment",
                    [new StockLineInput(item.Id, item.UnitId, 2, null, StockLineDirection.Out)], Post: true), ct));
                Take(item, 2);
            }

            if (daysAgo is 14 or 5)
            {
                var owed = await UseAsync<SupplierHandler, IReadOnlyList<SupplierListRow>>(h => h.ListAsync(null, owingOnly: true, cancellationToken: ct));
                if (owed.OrderByDescending(s => s.Balance).FirstOrDefault() is { } supplier)
                {
                    await UseAsync<SupplierHandler>(h => h.PayAsync(new PaySupplierCommand(supplier.Id, decimal.Round(supplier.Balance / 2, 2),
                        new SupplierPaymentInput("BANK", false, "BANK-" + daysAgo), "Part payment"), PaperWidth.Mm80, ct));
                }
            }
        }

        private Task ExpenseAsync(string category, string description, decimal amount, ExpensePaidFrom from) => UseAsync<ExpenseHandler>(h =>
            h.RecordAsync(new RecordExpenseCommand(null, category, description, amount, from, from == ExpensePaidFrom.Outside ? "Bank" : null, null, null),
                PaperWidth.Mm80, ct));

        private async Task DeliveryAsync(int supplier)
        {
            // What sold most first; what ran out or is low stays that way, to test the low stock list.
            var items = Pick(_quick.Where(i => _onHand.GetValueOrDefault(i.Id) > 20), 8);
            var lines = items.Select(i => new StockLineInput(i.Id, i.UnitId, i.ByWeight ? 50 : 24, decimal.Round(i.Price * 0.85m, 2))).ToList();
            await UseAsync<InventoryHandler>(h => h.SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, null,
                "DR-" + clock.UtcNow.ToOffset(Manila).ToString("MMdd", CultureInfo.InvariantCulture), null, null, lines, Post: true, SupplierId: _suppliers[supplier]), ct));
            foreach (var line in lines)
            {
                _onHand[line.ProductId] += line.Quantity;
            }
        }

        private async Task<CompleteSaleResult?> SellGoodsAsync(string method)
        {
            var (cart, total) = Basket(1 + _random.Next(5));
            if (cart.Count == 0)
            {
                return null;
            }

            var tender = method == "CASH"
                ? new TenderInput(method, Math.Ceiling(total / 100m) * 100m)
                : new TenderInput(method, total, "SAMPLE" + _random.Next(100000, 999999).ToString(CultureInfo.InvariantCulture));
            return await SaleAsync(new CartInput(PriceMode.Auto, cart), tender);
        }

        private (List<CartLineInput> Lines, decimal Total) Basket(int size)
        {
            var lines = new List<CartLineInput>();
            var total = 0m;
            foreach (var item in Pick(Stocked(_random.Next(10) < 7 ? _quick : _goods), size))
            {
                var quantity = item.ByWeight ? (1 + _random.Next(6)) / 2m : 1 + _random.Next(item.Price < 20 ? 5 : 2);
                lines.Add(new CartLineInput(item.Id, item.UnitId, quantity));
                total += decimal.Round(quantity * item.Price, 2, MidpointRounding.AwayFromZero);
                Take(item, quantity);
            }

            return (lines, total);
        }

        private async Task SellMenuAsync(List<Item> menu, CartInput cart)
        {
            var items = Pick(menu, 1 + _random.Next(3));
            await SaleAsync(cart with { Lines = [.. items.Select(i => new CartLineInput(i.Id, i.UnitId, 1))] }, new TenderInput("CASH", 500m));
        }

        /// <summary>One customer a day buys on credit, within the limit.</summary>
        private async Task ChargeAsync()
        {
            var customers = await UseAsync<CustomerHandler, IReadOnlyList<CustomerListRow>>(h => h.ListAsync(null, owingOnly: false, cancellationToken: ct));
            var able = customers.Where(c => c.Available > 150m).ToList();
            if (able.Count == 0)
            {
                return;
            }

            var customer = able[_random.Next(able.Count)];
            var lines = new List<CartLineInput>();
            var total = 0m;
            foreach (var item in Pick(Stocked(_quick), 6))
            {
                var quantity = item.ByWeight ? 3m : 2m;
                var amount = quantity * item.Price;
                if (total + amount > customer.Available)
                {
                    continue;
                }

                lines.Add(new CartLineInput(item.Id, item.UnitId, quantity));
                Take(item, quantity);
                total += amount;
            }

            if (lines.Count > 0)
            {
                await SaleAsync(new CartInput(PriceMode.Auto, lines, CustomerId: customer.Id), new TenderInput(PaymentMethodSetting.AccountCode, total));
            }
        }

        private async Task CollectAsync()
        {
            var owing = (await UseAsync<CustomerHandler, IReadOnlyList<CustomerListRow>>(h => h.ListAsync(null, owingOnly: false, cancellationToken: ct)))
                .Where(c => c.Balance > 100m).ToList();
            if (owing.Count > 0 && _random.Next(3) > 0)
            {
                var customer = owing[_random.Next(owing.Count)];
                var amount = Math.Max(50m, decimal.Round(customer.Balance / 3m / 50m, 0) * 50m);
                await UseAsync<CustomerPaymentHandler>(h => h.TakePaymentAsync(new TakePaymentCommand(customer.Id, amount, "CASH"), ct));
            }
        }

        /// <summary>Two orders on the way from suppliers, to receive as a test.</summary>
        private async Task OrdersAsync()
        {
            As(ManagerUsername);
            At(_today.AddDays(-1), 20, 30);
            for (var i = 0; i < 2; i++)
            {
                var lines = Pick(_goods.Where(g => _onHand.GetValueOrDefault(g.Id) < 20), 6)
                    .Select(g => new PurchaseOrderLineInput(g.Id, g.UnitId, 50, decimal.Round(g.Price * 0.85m, 2))).ToList();
                await UseAsync<PurchaseOrderHandler>(h => h.SaveAsync(new SavePurchaseOrderCommand(null, _suppliers[i], _today.AddDays(2 + i), "Sample order",
                    lines, MarkOrdered: true), ct));
            }
        }

        private async Task<CompleteSaleResult> SaleAsync(CartInput cart, TenderInput tender)
        {
            var result = await UseAsync<CheckoutHandler, CompleteSaleResult>(h => h.CompleteAsync(new CompleteSaleCommand(cart, [tender]), ct));
            _sales++;
            return result;
        }

        private IEnumerable<Item> Stocked(IEnumerable<Item> items) => items.Where(i => _onHand.GetValueOrDefault(i.Id) >= 12);

        private void Take(Item item, decimal quantity) => _onHand[item.Id] = _onHand.GetValueOrDefault(item.Id) - quantity;

        private List<Item> Pick(IEnumerable<Item> items, int count) => [.. items.OrderBy(_ => _random.Next()).Take(count)];

        private void At(DateOnly day, int hour, int minute = 0) =>
            clock.UtcNow = new DateTimeOffset(day.ToDateTime(new TimeOnly(hour, 0)).AddMinutes(minute), Manila).ToUniversalTime();

        private async Task SignInAsync(string username) =>
            _people[username] = await UseAsync<SignInHandler, SessionInfo>(h => h.SignInWithPinAsync(username, Pin, ct));

        /// <summary>Changes who is working without checking the PIN again: hashing one takes a phone a good part of a second.</summary>
        private void As(string username) => provider.GetRequiredService<ICurrentSession>().Start(_people[username]);

        private void Report(string step, double done) => progress?.Report(new SampleProgress(step, done));

        private async Task<T> UseAsync<TService, T>(Func<TService, Task<T>> action) where TService : notnull
        {
            ct.ThrowIfCancellationRequested();
            await using var scope = provider.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<TService>());
        }

        private async Task UseAsync<TService>(Func<TService, Task> action) where TService : notnull
        {
            ct.ThrowIfCancellationRequested();
            await using var scope = provider.CreateAsyncScope();
            await action(scope.ServiceProvider.GetRequiredService<TService>());
        }

        private static void Check(IReadOnlyList<CatalogImportIssue> errors)
        {
            if (errors.Count > 0)
            {
                throw new InvalidOperationException("Sample products: " + errors[0]);
            }
        }

        private static decimal Number(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);

        private static string Text(string file)
        {
            using var stream = typeof(SampleStoreBuilder).Assembly.GetManifestResourceStream(file)
                               ?? throw new InvalidOperationException($"{file} is missing from the app.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        private static List<Dictionary<string, string>> Records(string file)
        {
            var rows = Csv.Parse(Text(file));
            var header = rows[0].Fields;
            return [.. rows.Skip(1).Select(r => header.Select((name, i) => (name, Value: i < r.Fields.Count ? r.Fields[i] : string.Empty))
                .ToDictionary(x => x.name, x => x.Value, StringComparer.Ordinal))];
        }
    }
}
