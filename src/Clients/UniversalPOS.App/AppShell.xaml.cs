using UniversalPOS.App.Pages;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Navigation;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();

        // The menu follows the screen that is really open, also after Back or a cancelled move.
        Navigated += (_, e) => AppChrome.Current?.SetActive(e.Current?.Location?.OriginalString);

        // The menu: the two places with a screen of their own, and the tools of every service (docs/SPRINT-25.md).
        Routing.RegisterRoute(Routes.Manage, typeof(ManagePage));
        Routing.RegisterRoute(Routes.Whole, typeof(WholeBusinessPage));
        foreach (var service in ServiceMenu.All)
        {
            foreach (var tool in service.Tools)
            {
                Routing.RegisterRoute(tool.Route, ScreenOf(service, tool.Tool));
            }
        }

        // Screens pushed on top of Home or First run (back button returns).
        Routing.RegisterRoute(Routes.JoinAccount, typeof(JoinAccountPage));
        Routing.RegisterRoute(Routes.KioskSetup, typeof(KioskSetupPage));
        Routing.RegisterRoute(Routes.SelfOrderSetup, typeof(SelfOrderSetupPage));
        Routing.RegisterRoute(Routes.Users, typeof(UsersPage));
        Routing.RegisterRoute(Routes.Products, typeof(ProductsPage));
        Routing.RegisterRoute(Routes.ProductEdit, typeof(ProductEditPage));
        Routing.RegisterRoute(Routes.CatalogSetup, typeof(CatalogSetupPage));
        Routing.RegisterRoute(Routes.CatalogCsv, typeof(CatalogCsvPage));
        Routing.RegisterRoute(Routes.PriceCheck, typeof(PriceCheckPage));
        Routing.RegisterRoute(Routes.Stock, typeof(StockPage));
        Routing.RegisterRoute(Routes.StockItem, typeof(StockItemPage));
        Routing.RegisterRoute(Routes.StockDocuments, typeof(StockDocumentsPage));
        Routing.RegisterRoute(Routes.StockDocument, typeof(StockDocumentPage));
        Routing.RegisterRoute(Routes.StockCount, typeof(StockCountPage));
        Routing.RegisterRoute(Routes.OpenSack, typeof(OpenSackPage));
        Routing.RegisterRoute(Routes.Transfers, typeof(TransfersPage));
        Routing.RegisterRoute(Routes.Transfer, typeof(TransferPage));
        Routing.RegisterRoute(Routes.ServiceMove, typeof(ServiceMovePage));
        Routing.RegisterRoute(Routes.Serials, typeof(SerialsPage));
        Routing.RegisterRoute(Routes.StoreOrder, typeof(StoreOrderPage));
        Routing.RegisterRoute(Routes.Jobs, typeof(JobsPage));
        Routing.RegisterRoute(Routes.Job, typeof(JobPage));
        Routing.RegisterRoute(Routes.Quotations, typeof(QuotationsPage));
        Routing.RegisterRoute(Routes.Quotation, typeof(QuotationPage));
        Routing.RegisterRoute(Routes.Reservations, typeof(ReservationsPage));
        Routing.RegisterRoute(Routes.Reservation, typeof(ReservationPage));
        Routing.RegisterRoute(Routes.Installments, typeof(InstallmentsPage));
        Routing.RegisterRoute(Routes.GadgetSettings, typeof(GadgetSettingsPage));
        Routing.RegisterRoute(Routes.Till, typeof(TillPage));
        Routing.RegisterRoute(Routes.FoodTill, typeof(TillPage));
        Routing.RegisterRoute(Routes.Sales, typeof(SalesPage));
        Routing.RegisterRoute(Routes.SaleDetails, typeof(SaleDetailsPage));
        Routing.RegisterRoute(Routes.PrinterSettings, typeof(PrinterSettingsPage));
        Routing.RegisterRoute(Routes.Customers, typeof(CustomersPage));
        Routing.RegisterRoute(Routes.Customer, typeof(CustomerPage));
        Routing.RegisterRoute(Routes.CustomerEdit, typeof(CustomerEditPage));
        Routing.RegisterRoute(Routes.SaleReturn, typeof(SaleReturnPage));
        Routing.RegisterRoute(Routes.BirRegistration, typeof(BirRegistrationPage));
        Routing.RegisterRoute(Routes.Records, typeof(RecordsPage));
        Routing.RegisterRoute(Routes.CashDrawer, typeof(CashDrawerPage));
        Routing.RegisterRoute(Routes.Readings, typeof(ReadingsPage));
        Routing.RegisterRoute(Routes.Suppliers, typeof(SuppliersPage));
        Routing.RegisterRoute(Routes.Supplier, typeof(SupplierPage));
        Routing.RegisterRoute(Routes.SupplierEdit, typeof(SupplierEditPage));
        Routing.RegisterRoute(Routes.PurchaseOrders, typeof(PurchaseOrdersPage));
        Routing.RegisterRoute(Routes.PurchaseOrder, typeof(PurchaseOrderPage));
        Routing.RegisterRoute(Routes.Expenses, typeof(ExpensesPage));
        Routing.RegisterRoute(Routes.Dashboard, typeof(DashboardPage));
        Routing.RegisterRoute(Routes.Reports, typeof(ReportsPage));
        Routing.RegisterRoute(Routes.InventoryValue, typeof(InventoryValuePage));
        Routing.RegisterRoute(Routes.DeliveryReport, typeof(DeliveryReportPage));
        Routing.RegisterRoute(Routes.Delivery, typeof(DeliveryPage));
        Routing.RegisterRoute(Routes.Services, typeof(ServicesPage));
        Routing.RegisterRoute(Routes.ServiceWallets, typeof(ServiceWalletsPage));
        Routing.RegisterRoute(Routes.TodaysMenu, typeof(TodaysMenuPage));
        Routing.RegisterRoute(Routes.FoodSettings, typeof(FoodSettingsPage));
        Routing.RegisterRoute(Routes.StoreModules, typeof(StoreModulesPage));
        Routing.RegisterRoute(Routes.FastOrder, typeof(FastOrderPage));
        Routing.RegisterRoute(Routes.ReadyList, typeof(ReadyListPage));
        Routing.RegisterRoute(Routes.FastSetup, typeof(FastSetupPage));
        Routing.RegisterRoute(Routes.MenuBoard, typeof(MenuBoardPage));
        Routing.RegisterRoute(Routes.Meals, typeof(MealsPage));
        Routing.RegisterRoute(Routes.ItemSizes, typeof(ItemSizesPage));
        Routing.RegisterRoute(Routes.Recipes, typeof(RecipesPage));
        Routing.RegisterRoute(Routes.RecipeEdit, typeof(RecipeEditPage));
        Routing.RegisterRoute(Routes.Backup, typeof(BackupPage));
        Routing.RegisterRoute(Routes.Settings, typeof(SettingsPage));
        Routing.RegisterRoute(Routes.LockedUsers, typeof(LockedUsersPage));
        Routing.RegisterRoute(Routes.UserEdit, typeof(UserEditPage));
        Routing.RegisterRoute(Routes.Roles, typeof(RolesPage));
        Routing.RegisterRoute(Routes.RoleEdit, typeof(RoleEditPage));
        Routing.RegisterRoute(Routes.Business, typeof(BusinessPage));
        Routing.RegisterRoute(Routes.SecuritySettings, typeof(SecuritySettingsPage));
        Routing.RegisterRoute(Routes.LastPiece, typeof(LastPiecePage));
        Routing.RegisterRoute(Routes.AuditLog, typeof(AuditLogPage));
        Routing.RegisterRoute(Routes.CloudAccount, typeof(CloudAccountPage));
        Routing.RegisterRoute(Routes.DeviceTransfer, typeof(DeviceTransferPage));
        Routing.RegisterRoute(Routes.Sync, typeof(SyncPage));
        Routing.RegisterRoute(Routes.ChangeCredentials, typeof(ChangeCredentialsPage));
    }

    private static Type ScreenOf(MenuService service, ServiceTool tool) => tool switch
    {
        ServiceTool.Reports => typeof(ReportsPage),
        _ when service.Area is null => typeof(ServiceWalletsPage),
        ServiceTool.Products => typeof(ProductsPage),
        ServiceTool.Categories => typeof(CategoriesPage),
        ServiceTool.Receive => typeof(StockDocumentPage),
        ServiceTool.Sales => typeof(SalesPage),
        ServiceTool.Stock => typeof(StockPage),
        ServiceTool.Orders when service.Area == BusinessArea.Store => typeof(StoreOrdersPage),
        ServiceTool.Orders when service.Area == BusinessArea.FastFood => typeof(ReadyListPage),
        _ => typeof(ServiceToolPage),
    };
}
