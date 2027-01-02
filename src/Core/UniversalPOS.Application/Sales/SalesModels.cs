using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

public static class SalesEvents
{
    public const string SaleCompleted = "sales.sale.completed";
    public const string SaleVoided = "sales.sale.voided";
    public const string PriceBreaksSet = "catalog.price_breaks.set";
}

/// <summary>One cart line as the till keeps it. Prices are always looked up again; only an override price is taken from here.</summary>
/// <param name="Quantity">Quantity of <paramref name="UnitId"/> (e.g. 2.5 KG or 3 SACK).</param>
/// <param name="OverridePrice">A changed unit price (products that allow it; needs sales.price_override).</param>
/// <param name="Discount">Line discount as ₱ or, with <paramref name="DiscountPercent"/>, as % of the line.</param>
/// <param name="Amount">Set when the line was entered as "₱ amount" (shown on the line; the quantity is what is sold).</param>
/// <param name="Note">Note on the item ("walang sibuyas"), and the free add-on choices ("Spicy") (Sprint 08e).</param>
/// <param name="AddOnOf">For an add-on or set-meal choice: the index of the item line it belongs to (an earlier line).</param>
/// <param name="AddOnGroupId">The add-on group the choice comes from; its price comes from the group, never from the till.</param>
/// <param name="OrderLineId">The open-order line this cart line shows (Sprint 08e Step 2); null for a new item.</param>
/// <param name="SentAt">When the line was sent to the kitchen; a sent line can't be changed, only cancelled.</param>
/// <param name="Picks">Group SC/PWD by picked items (Sprint 08e Step 3): how much of this line each beneficiary ate.</param>
/// <param name="MealId">The meal this item is made into (Sprint 12): each part of the meal follows as a line with this one as
/// <paramref name="AddOnOf"/> and the part's id as <paramref name="AddOnGroupId"/>.</param>
/// <param name="MealLarge">The large version of the meal: its parts are in their large size.</param>
/// <param name="Serials">The units' serial numbers (Sprint 14), one per base unit.</param>
/// <param name="SalespersonId">Who sold this item, when not the cart's salesperson.</param>
/// <param name="AgreedLine">The item of the cart's quotation, reservation or repair this line sells: its agreed price holds, up to its
/// quantity.</param>
public sealed record CartLineInput(
    Guid ProductId,
    Guid UnitId,
    decimal Quantity,
    decimal? OverridePrice = null,
    decimal Discount = 0,
    bool DiscountPercent = false,
    decimal? Amount = null,
    string? Note = null,
    int? AddOnOf = null,
    Guid? AddOnGroupId = null,
    Guid? OrderLineId = null,
    DateTimeOffset? SentAt = null,
    IReadOnlyList<SpecialPick>? Picks = null,
    Guid? MealId = null,
    bool MealLarge = false,
    IReadOnlyList<string>? Serials = null,
    Guid? SalespersonId = null,
    int? AgreedLine = null);

/// <param name="ChannelId">Delivery channel (Sprint 08e Step 4, delivery orders only): its own prices apply.</param>
/// <param name="ChannelOrderId">The delivery app's own order number, typed in by hand.</param>
/// <param name="SalespersonId">Who sold the items (Sprint 14), when it is not the cashier.</param>
/// <param name="QuotationId">Sells this quotation or package at its prices; <paramref name="ReservationId"/> picks up a reservation;
/// <paramref name="JobOrderId"/> bills a repair. At most one of the three.</param>
/// <param name="FastFood">Rung up on the Fast food and café screen (Sprint 12): paying it makes an order number and a kitchen ticket.</param>
/// <param name="SelfOrderId">The customer's own order from a kiosk that this cart came from (Sprint 19): paying it takes that order off
/// the "Waiting to pay" list in the same transaction.</param>
/// <param name="StoreOrderId">The customer's QR order that is picked up (docs/SPRINT-48.md): paying it ends the order and its hold in the same transaction.</param>
public sealed record CartInput(
    PriceMode PriceMode,
    IReadOnlyList<CartLineInput> Lines,
    decimal SaleDiscount = 0,
    bool SaleDiscountPercent = false,
    string? CustomerName = null,
    Guid? CustomerId = null,
    Compliance.SpecialDiscountInput? Special = null,
    OrderType OrderType = OrderType.None,
    Guid? ChannelId = null,
    string? ChannelOrderId = null,
    bool FastFood = false,
    Guid? SalespersonId = null,
    Guid? QuotationId = null,
    Guid? ReservationId = null,
    Guid? JobOrderId = null,
    Guid? SelfOrderId = null,
    Guid? StoreOrderId = null)
{
    /// <summary>Only for a price question without an order: the food service that asks.</summary>
    internal Domain.Catalog.BusinessArea? Service { get; init; }

    public static CartInput Empty { get; } = new(PriceMode.Auto, []);
}

public sealed record UnitChoice(Guid UnitId, string Code, decimal QuantityInBase, int DecimalPlaces);

/// <param name="StockWarning">Set when the cart takes more than the store shows on hand (the sale is still allowed).</param>
/// <param name="BreakHint">The product unit's price breaks, e.g. "10+ ₱1,150 · 50+ ₱1,120".</param>
public sealed record PricedLine(
    int Index,
    Guid ProductId,
    string Sku,
    string Name,
    Guid UnitId,
    string UnitCode,
    int DecimalPlaces,
    decimal Quantity,
    decimal QuantityInBase,
    decimal UnitPrice,
    decimal ListPrice,
    LinePriceSource PriceSource,
    decimal Gross,
    decimal Discount,
    decimal Net,
    decimal? Amount,
    bool AllowPriceOverride,
    string? StockWarning,
    string? BreakHint,
    IReadOnlyList<UnitChoice> Units,
    decimal SpecialDiscount = 0,
    decimal VatExemption = 0,
    bool HasSpecial = false,
    string? Note = null,
    int? AddOnOf = null,
    bool IsMenuItem = false,
    string? MealName = null,
    bool IsMealPart = false,
    Domain.Gadgets.SerialTracking SerialKind = Domain.Gadgets.SerialTracking.None,
    IReadOnlyList<string>? Serials = null,
    string? WarrantyText = null,
    string? SalespersonName = null,
    string? FullName = null)
{
    /// <summary>When bundles were used: how the line was made, e.g. 25 KG for ₱1,020 and 1 KG at ₱44 (docs/SPRINT-50.md).</summary>
    public IReadOnlyList<Domain.Sales.PricePart>? Parts { get; init; }

    /// <summary>The bundles this unit is sold in.</summary>
    internal IReadOnlyList<Domain.Sales.ActiveBreak> Bundles { get; init; } = [];

    /// <summary>For the screen: receipts and records keep <see cref="Name"/>, the receipt name, which is cut to fit the paper.</summary>
    public string ScreenName => FullName ?? Name;

    /// <summary>Units still to scan before the sale can be paid.</summary>
    public int SerialsMissing => SerialKind == Domain.Gadgets.SerialTracking.None ? 0
        : Math.Max(0, (int)Math.Ceiling(QuantityInBase) - (Serials?.Count ?? 0));
}

/// <param name="MaxDiscountPercent">Largest line or sale discount in the cart, as % (compared with the cashier limit).</param>
/// <param name="ServiceCharge">Service charge added to the total (Sprint 08e Step 3); it is not one of <paramref name="Lines"/>.</param>
public sealed record PricedCart(
    IReadOnlyList<PricedLine> Lines,
    decimal Gross,
    decimal LineDiscounts,
    decimal SaleDiscount,
    decimal Total,
    decimal VatableSales,
    decimal Vat,
    decimal VatExemptSales,
    decimal ZeroRatedSales,
    decimal ItemCount,
    decimal MaxDiscountPercent,
    decimal DiscountLimitPercent,
    bool HasOverride,
    decimal SpecialDiscounts = 0,
    decimal VatExemptions = 0,
    string? SpecialType = null,
    string? SpecialNote = null,
    bool AskBuyerDetails = false,
    decimal ServiceCharge = 0,
    string? ServiceChargeLabel = null,
    string? ChannelName = null,
    decimal DepositHeld = 0,
    string? AgreedNote = null)
{
    /// <summary>Per product the service whose stock it leaves (docs/SPRINT-39.md).</summary>
    internal IReadOnlyDictionary<Guid, BusinessArea> Places { get; init; } = new Dictionary<Guid, BusinessArea>();
}

/// <summary>The part a bank or lender pays the store later (Sprint 14).</summary>
public sealed record InstallmentInput(string Lender, int Months, string ApprovalCode);

/// <summary>Money handed over in one way of paying.</summary>
public sealed record TenderInput(string MethodCode, decimal Amount, string? Reference = null, InstallmentInput? Installment = null);

/// <param name="Buyer">Buyer's registered name, address and TIN for the document (asked at or above the configured amount).</param>
/// <param name="OpenOrderId">Pays this open order (Sprint 08e Step 2), or part of it (Step 3 split bill): every cart line is
/// one of the order's items, at most its unpaid quantity. The order closes in the same transaction once nothing is left.</param>
/// <param name="Tip">Cash tip (Sprint 08e Step 3, when tips are on): taken out of the cash handed over and kept in the
/// drawer as a non-sale line.</param>
/// <param name="TicketWidth">Paper width of the kitchen tickets a fast order prints.</param>
/// <param name="SellAnyway">The person was told that an item is out of stock or in another till's sale (<see cref="LastPieceException"/>)
/// and goes on. It still needs the right to do so.</param>
public sealed record CompleteSaleCommand(CartInput Cart, IReadOnlyList<TenderInput> Tenders, Guid? ApprovalId = null,
    Compliance.BuyerInput? Buyer = null, DiscountRecipientInput? DiscountRecipient = null, Guid? OpenOrderId = null, decimal Tip = 0,
    Abstractions.Hardware.PaperWidth TicketWidth = Abstractions.Hardware.PaperWidth.Mm80, bool SellAnyway = false);

/// <summary>Optional name and ID number of the customer who got a cashier or manager discount (internal record).</summary>
public sealed record DiscountRecipientInput(string? Name, string? IdNumber);

/// <param name="Charged">Part charged to the customer's account (utang).</param>
/// <param name="CustomerBalance">The customer's balance after the sale, when a customer was chosen.</param>
/// <param name="SeriesNumber">The terminal's series number of the sale (BIR series).</param>
/// <param name="OrderCode">A fast order's number ("A27"), and its tickets for the kitchen printers.</param>
public sealed record CompleteSaleResult(Guid SaleId, string Number, decimal Total, decimal Tendered, decimal Change, bool PaidWithCash,
    decimal Charged = 0, decimal? CustomerBalance = null, string? SeriesNumber = null, string? OrderCode = null,
    IReadOnlyList<Food.KitchenTicketPrint>? KitchenTickets = null);

public sealed record VoidSaleCommand(Guid SaleId, string Reason, Guid? ApprovalId = null);

public sealed record HoldCartCommand(CartInput Cart, string? Label = null);

public sealed record HeldCartRow(Guid Id, string Label, DateTimeOffset CreatedAt, int LineCount, string CashierName, bool FastFood = false);

/// <summary>A product tile on the till.</summary>
/// <param name="OnHandText">Stock in the base unit, e.g. "120 KG", or null for non-stock items.</param>
public sealed record TillTile(
    Guid ProductId,
    string Sku,
    string Name,
    Guid UnitId,
    string UnitCode,
    decimal? Price,
    string? OnHandText,
    bool IsLow,
    string? ImageFile,
    string? BreakHint,
    bool AllowsDecimals,
    bool IsMenuItem = false,
    bool SoldOut = false,
    bool HasAddOns = false,
    bool HasSizes = false,
    bool HasMeals = false);

public sealed record TillCategory(Guid Id, string Name);

/// <summary>Which items a till lists: everything, menu items only (Carinderia till) or everything but menu items (Sell till).</summary>
public enum TillProducts
{
    All = 0,
    MenuOnly = 1,
    ExceptMenu = 2,
}

public sealed record SaleListRow(
    Guid Id,
    string Number,
    DateTimeOffset OccurredAt,
    decimal Total,
    string Payment,
    string CashierName,
    int LineCount,
    bool IsVoided,
    string? SeriesNumber = null)
{
    /// <summary>The services on this receipt; the Sell screen can put goods of the Store and of Computers on one.</summary>
    public BusinessArea Services { get; init; } = BusinessArea.Store;

    /// <summary>"Dine-in" or "Take-out, A12"; null for goods.</summary>
    public string? OrderText { get; init; }
}

/// <param name="Amount">What this service sold; a receipt of two services counts its own lines in each.</param>
public sealed record ServiceSales(BusinessArea Service, int Count, decimal Amount);

public sealed record PaymentTotal(string MethodCode, string MethodName, decimal Amount, int Count);

/// <param name="Total">Completed (not voided) sales.</param>
public sealed record SalesDay(DateOnly Day, IReadOnlyList<SaleListRow> Rows, int Count, decimal Total, decimal Voided,
    IReadOnlyList<PaymentTotal> ByMethod, bool AllUsers)
{
    /// <summary>Completed sales per service, those that are on or sold something, in menu order.</summary>
    public IReadOnlyList<ServiceSales> ByService { get; init; } = [];
}

public sealed record SaleLineView(int LineNumber, string Name, string Sku, string UnitCode, decimal Quantity, decimal UnitPrice,
    decimal ListPrice, LinePriceSource PriceSource, decimal Discount, decimal Net, string? Note = null, int? ParentLineNumber = null, string? MealName = null,
    IReadOnlyList<string>? Serials = null, string? WarrantyText = null, string? SalespersonName = null)
{
    /// <summary>"25 KG for ₱1,020.00" when the line was sold in bundles (docs/SPRINT-50.md).</summary>
    public string? BundleText { get; init; }
}

public sealed record SalePaymentView(string MethodName, decimal Amount, decimal Tendered, decimal Change, string? Reference);

public sealed record SaleDetails(
    Guid Id,
    string Number,
    DateTimeOffset OccurredAt,
    string CashierName,
    string? CustomerName,
    PriceMode PriceMode,
    IReadOnlyList<SaleLineView> Lines,
    IReadOnlyList<SalePaymentView> Payments,
    decimal Gross,
    decimal Discounts,
    decimal Total,
    decimal Vat,
    decimal Change,
    bool IsVoided,
    string? VoidNumber,
    string? VoidReason,
    bool CanVoidToday,
    string? SeriesNumber = null,
    string? SpecialType = null,
    decimal SpecialDiscounts = 0,
    decimal VatExemptions = 0,
    decimal Returned = 0,
    bool HasReturns = false,
    string? BuyerName = null,
    string? DiscountRecipient = null,
    OrderType OrderType = OrderType.None,
    string? OrderCode = null,
    bool OrderInKitchen = false);

/// <param name="Price">For each; or for all of it together when it is a <paramref name="Bundle"/> (docs/SPRINT-50.md).</param>
public sealed record PriceBreakInput(decimal MinQuantity, decimal Price, bool Bundle = false);

public sealed record SetPriceBreaksCommand(Guid ProductId, Guid UnitId, IReadOnlyList<PriceBreakInput> Breaks, Guid? ApprovalId = null);

public sealed record UnitPriceBreaks(Guid UnitId, string UnitCode, IReadOnlyList<PriceBreakInput> Breaks);

public sealed record SetProductImageCommand(Guid ProductId, string? FileName, Guid? ApprovalId = null);
