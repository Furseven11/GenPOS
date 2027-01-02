using DevicePlatform = UniversalPOS.Domain.Devices.DevicePlatform;

namespace UniversalPOS.App.Services.Ui;

/// <summary>
/// Navigation and dialogs for view models. Keeps view models free of MAUI types so they stay simple to test.
/// Routes are the constants on <see cref="Routes"/>.
/// </summary>
public interface INavigator
{
    Task GoToAsync(string route, IDictionary<string, object>? parameters = null);

    Task BackAsync();

    Task<bool> ConfirmAsync(string title, string message, string accept = "Yes", string cancel = "No");

    Task AlertAsync(string title, string message);

    /// <summary>Asks for a line of text; null when cancelled.</summary>
    Task<string?> PromptAsync(string title, string message, string accept = "OK", int maxLength = 200);

    /// <summary>Lets the user pick one of the options; null when cancelled.</summary>
    Task<string?> ChooseAsync(string title, IReadOnlyList<string> options);
}

/// <summary>Runs work on the UI thread.</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

/// <summary>Facts about the device the app runs on.</summary>
public interface IAppEnvironment
{
    string DeviceName { get; }

    DevicePlatform Platform { get; }

    string AppVersion { get; }

    /// <summary>
    /// The X.Y.Z version people see ("0.16.0"). The one source is ApplicationDisplayVersion in the app project;
    /// Windows reports it with a fourth part (0.16.0.0), which is dropped here.
    /// </summary>
    string DisplayVersion { get; }
}

/// <summary>Kinds of short messages (toasts). Colour, icon and how long they stay follow the kind.</summary>
public enum NoticeKind
{
    Success,
    Info,
    Warning,
    Error,
}

/// <summary>
/// One way for every screen to give feedback: brief toasts for results, dialogs for decisions.
/// Messages must be plain words for a cashier: never SQL, stack traces, file paths or secrets.
/// Field mistakes stay next to the field on the screen; toasts are for the result of an action.
/// </summary>
public interface INotifier
{
    /// <summary>Shows a toast. The same message shown again while it is still on screen is not repeated.</summary>
    void Show(NoticeKind kind, string message, string? title = null);

    /// <summary>Asks before a consequential action (delete, void, sign out). True when the user accepts.</summary>
    Task<bool> ConfirmAsync(string title, string message, string accept, string cancel = "Cancel");
}

/// <summary>
/// Asks a manager for their username and PIN on this screen. Returns the approval id, or null when cancelled.
/// </summary>
public interface IApprovalPrompt
{
    Task<Guid?> RequestAsync(string permission, CancellationToken cancellationToken = default);
}

/// <summary>Lets the user pick a text file to read, or choose where to save one (CSV import/export).</summary>
public interface IFileExchange
{
    /// <summary>Returns the file name and its text, or null when cancelled.</summary>
    Task<(string FileName, string Text)?> PickTextFileAsync(CancellationToken cancellationToken = default);

    /// <summary>Returns where the file was saved, or null when cancelled.</summary>
    Task<string?> SaveTextFileAsync(string suggestedName, string text, CancellationToken cancellationToken = default);

    /// <summary>Saves bytes (e.g. a label picture); returns where, or null when cancelled.</summary>
    Task<string?> SaveFileAsync(string suggestedName, Stream content, CancellationToken cancellationToken = default);

    /// <summary>Lets the user pick any file (a backup file); null when cancelled.</summary>
    Task<PickedFile?> PickFileAsync(string title, CancellationToken cancellationToken = default);
}

/// <summary>A file the user picked; opened only when needed.</summary>
public sealed record PickedFile(string FileName, Func<Task<Stream>> OpenReadAsync);

public static class Routes
{
    // Top-level screens (absolute routes; navigating to them clears the back stack).
    public const string Startup = "//startup";
    public const string FirstRun = "//firstrun";
    public const string FirstUser = "//firstuser";
    public const string SignIn = "//signin";
    public const string Home = "//home";

    /// <summary>This device is a self-ordering kiosk (docs/SPRINT-19.md).</summary>
    public const string Kiosk = "//kiosk";

    // The menu (docs/SPRINT-25.md). The tools of each service have their own routes: see ServiceMenu ("store-products").
    public const string Manage = "manage";
    public const string Whole = "whole";

    // Pushed screens.
    public const string JoinAccount = "joinaccount";
    public const string KioskSetup = "setupkiosk";
    public const string Users = "users";
    public const string LockedUsers = "lockedusers";
    public const string UserEdit = "useredit";
    public const string Roles = "roles";
    public const string RoleEdit = "roleedit";
    public const string Business = "business";
    public const string SecuritySettings = "securitysettings";
    public const string LastPiece = "lastpiece";
    public const string AuditLog = "auditlog";
    public const string CloudAccount = "cloudaccount";
    public const string DeviceTransfer = "devicetransfer";

    public const string Sync = "sync";
    public const string ChangeCredentials = "changecredentials";
    public const string Products = "products";
    public const string ProductEdit = "productedit";
    public const string CatalogSetup = "catalogsetup";
    public const string CatalogCsv = "catalogcsv";
    public const string PriceCheck = "pricecheck";
    public const string Stock = "stock";
    public const string StockItem = "stockitem";
    public const string StockDocuments = "stockdocuments";
    public const string StockDocument = "stockdocument";
    public const string StockCount = "stockcount";
    public const string OpenSack = "opensack";

    /// <summary>Stock transfers between the stores of the business (docs/SPRINT-13.md).</summary>
    public const string Transfers = "transfers";
    public const string Transfer = "transfer";

    /// <summary>Goods from one service of this branch to another (docs/SPRINT-39.md).</summary>
    public const string ServiceMove = "servicemove";

    // Computers and gadgets (docs/SPRINT-14.md).
    public const string Serials = "serials";
    /// <summary>QR orders (docs/SPRINT-48.md): the list is a tool of the Store, one order is opened from it.</summary>
    public const string StoreOrders = "store-orders";
    public const string StoreOrder = "storeorder";

    /// <summary>A held QR order the till opens to be paid.</summary>
    public const string StoreOrderParameter = "storeorder";

    public const string Jobs = "jobs";
    public const string Job = "job";
    public const string Quotations = "quotations";
    public const string Quotation = "quotation";
    public const string Reservations = "reservations";
    public const string Reservation = "reservation";
    public const string Installments = "installments";
    public const string GadgetSettings = "gadgetsettings";

    /// <summary>Query parameters that open Sell with the items of a quotation, reservation or job.</summary>
    public const string QuotationParameter = "quotation";
    public const string ReservationParameter = "reservation";
    public const string JobParameter = "job";

    /// <summary>Query parameter that carries a serial number.</summary>
    public const string SerialParameter = "serial";

    public const string Till = "till";

    /// <summary>The Carinderia till: the same Sell screen with menu items and the food controls only (opened with <see cref="ModeParameter"/>).</summary>
    public const string FoodTill = "foodtill";

    public const string ModeParameter = "mode";

    /// <summary>Values of <see cref="ModeParameter"/> on the stock documents screen: count sheets only.</summary>
    public const string CountMode = "count";

    /// <summary>The item a new stock document starts with.</summary>
    public const string ProductParameter = "product";

    public const string FoodMode = "food";
    public const string Sales = "sales";
    public const string SaleDetails = "sale";
    public const string PrinterSettings = "printersettings";
    public const string Customers = "customers";
    public const string Customer = "customer";
    public const string CustomerEdit = "customeredit";
    public const string SaleReturn = "salereturn";
    public const string BirRegistration = "birregistration";
    public const string Records = "records";
    public const string CashDrawer = "cashdrawer";
    public const string Readings = "readings";
    public const string Suppliers = "suppliers";
    public const string Supplier = "supplier";
    public const string SupplierEdit = "supplieredit";
    public const string PurchaseOrders = "purchaseorders";
    public const string PurchaseOrder = "purchaseorder";
    public const string Expenses = "expenses";
    public const string Dashboard = "dashboard";
    public const string Services = "services";
    public const string ServiceWallets = "servicewallets";
    public const string Reports = "reports";
    public const string InventoryValue = "inventoryvalue";
    public const string DeliveryReport = "deliveryreport";
    public const string Delivery = "delivery";
    public const string DeliveryParameter = "delivery";
    public const string Settings = "settings";
    public const string TodaysMenu = "todaysmenu";
    public const string FoodSettings = "foodsettings";

    /// <summary>Query parameter (a <c>BusinessArea</c>) that keeps a shared screen to the items of one business.</summary>
    public const string AreaParameter = "area";

    /// <summary>Query parameter (a <c>ServiceTool</c>): which tool of the service a shared screen is.</summary>
    public const string ToolParameter = "tool";

    /// <summary>Query parameter (a <c>ProductKind</c>) that keeps the product list to menu items or to goods and supplies.</summary>
    public const string KindParameter = "kind";

    /// <summary>Value of <see cref="ModeParameter"/>: the product list lets the user bring existing products into the business.</summary>
    public const string PickMode = "pick";

    /// <summary>"What does this store sell?" (docs/SPRINT-12.md).</summary>
    public const string StoreModules = "storemodules";

    // Fast food and café (docs/SPRINT-12.md).
    public const string FastOrder = "fastorder";
    public const string ReadyList = "readylist";
    public const string FastSetup = "fastsetup";
    public const string MenuBoard = "menuboard";
    public const string Meals = "meals";
    public const string ItemSizes = "itemsizes";
    public const string Recipes = "recipes";
    public const string RecipeEdit = "recipeedit";
    public const string SelfOrderSetup = "selfordering";

    /// <summary>Query parameter that carries the size (unit) of a recipe.</summary>
    public const string UnitParameter = "unit";

    /// <summary>Query parameter that opens Sell on one of its panels (<see cref="OrdersPanel"/>).</summary>
    public const string PanelParameter = "panel";

    public const string OrdersPanel = "orders";

    /// <summary>Value of <see cref="ModeParameter"/> on the product screen: it opens with the Add stock box ready.</summary>
    public const string AddStockMode = "add";
    public const string Backup = "backup";

    /// <summary>Query parameter that carries the supplier of a new purchase order.</summary>
    public const string SupplierParameter = "supplier";

    /// <summary>Query parameter that carries a scanned barcode to the product screen ("Add product" from price check).</summary>
    public const string BarcodeParameter = "barcode";

    /// <summary>Query parameter that carries the type of a new stock document.</summary>
    public const string TypeParameter = "type";

    /// <summary>Query parameter that carries an entity id (user, role) to an edit screen.</summary>
    public const string IdParameter = "id";
}
