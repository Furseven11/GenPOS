# Reference: Bigasan & Agrivet tracker and POS video

The owner chose these two files (Dec 12, 2026) as a **main reference** for what UniversalPOS must do for a
Philippine rice retail store (*bigasan*) that also sells animal feeds and agrivet/grocery items. They show how
such a store works today with a spreadsheet. Use them for **what the business needs**; keep our own design
rules (`CLAUDE.md`, `docs/ARCHITECTURE.md`, `docs/DATABASE.md`, `docs/SECURITY.md`, `docs/COMPLIANCE-PH.md`)
for **how** we build it.

| Source | Where it is | In git? |
|---|---|---|
| *Bigasan & Agrivet Automated Tracker* (Google Sheets template exported to `.xlsx`, 12 sheets) | Uploaded by the owner in the project thread; not in the repo | **No.** Its Settings sheet holds a real-looking owner name, e-mail address and phone number, and it has customer rows. Described here instead (CLAUDE.md: no personal data in the repo) |
| Tutorial screen recording `download.mp4` (15 min 25 s, 1280×720) | Project files: `/mnt/project-files/download.mp4` | **No** (61 MB) |
| Key frames from the video | Project files: `/mnt/project-files/reference/bigasan-video/` (`pos-register.png`, `pos-cart.png`, `products-sheet.png`, `products-list.png`, `statement-of-account.png`, `dashboard.png`) | No |

## 1. What the reference is

A Google Sheets workbook sold as a template ("Rice & Agrivet Business Advanced Tracker POS"), plus a
**Google Apps Script web app** called **"Bigasan & Feeds POS"** that writes into the sheets. The video is
the seller's tutorial: copy the sheet, deploy the Apps Script as a web app, then use the POS screen and walk
through every sheet. The narration is in the audio track; it was **not transcribed** (no free offline
speech model could be downloaded in the build environment), so this summary is from the screen and the
workbook's formulas.

Business profile it assumes: single store, cashier plus a few staff, sells **rice by the sack and by the
kilo**, **feeds** by the sack (25 kg / 50 kg) and by the kilo/pack, **eggs by the tray/piece**, and grocery
items (oil, soy sauce, vinegar, sugar) by the bottle/pack. Many customers buy on **credit (utang)** and pay
in parts. Retail and **wholesale** prices exist side by side. Default tax setting in the template:
**Non-VAT**.

## 2. Sheets, one by one

| # | Sheet | Purpose | Columns / content | Logic worth copying |
|---|---|---|---|---|
| 1 | **Settings** | Business profile and the pick-lists every other sheet uses | Business name, address, TIN, contact, tax classification, owner, e-mail, default wholesale threshold (10). Lists: staff ("Handled by"), payment methods (Cash, Credit, GCash, Bank Transfer, Others), tax classifications (Non-VAT, VAT-Registered, VAT-Exempt, Zero-Rated), sale types (Retail, Wholesale), units (Bottle, Box, Bundle, Can, Dozen, Kg, Pack, Piece, Sack, Tray), categories (Rice, Feeds, Grocery) | Everything configurable, nothing hard-coded |
| 2 | **Dashboard** | Owner's overview with a period filter (Today, Yesterday, Last 7 / 30 days, Custom, All time) | KPI tiles: Total sales, COGS, Gross profit, Total expenses, Net profit, Inventory value at cost, Total utang (AR), Low/zero-stock count. Charts: financial breakdown, top 10 expenses, inventory health (in/low/out SKU counts), AR vs collections doughnut. Tables: **top 10 best-selling products** (qty, revenue), **top debtors** (credit limit, utang, balance, risk) | Exactly the "on-device reports" list for Sprint 08 |
| 3 | **Products** | Product master | ID (`P-101`…), Category, Name, Unit, CurrentStock (computed), Cost, RetailPrice, WholesalePrice, **WholesaleThreshold**, ReorderLevel, Image (inline base64) | One retail and one wholesale price per product, wholesale applies from a quantity threshold |
| 4 | **Credits & Payments** | Customer credit ledger | *Credits/Utang*: timestamp, order ID, customer, amount, type (`Debit (Utang)` or `Void Reversal`), remarks. *Payments*: date, customer, amount paid, method, remarks (downpayment at POS, partial payment). *Statement of account* for one customer and a date range (all / utang only / payments only) with total utang, payments, outstanding balance, status. *Creditor summary*: per customer credit limit, total utang, total payments, balance, Paid/Unpaid, filters | Append-only debit/credit lines, voids as reversal lines, statement per customer, aging-style summary |
| 5 | **Customers** | Customer list | Name, customer ID (`C001`), contact number, **credit limit** | Credit limit per customer |
| 6 | **Sales** | Sale header written by the POS | OrderID (`SO-yyyyMMddHHmmss`), date, customer, sale type, payment method, subtotal, discount, grand total, tendered, change | |
| 7 | **SalesItems** | Sale lines | OrderID, ItemID, ItemName, Qty, Unit, Price, ItemTotal, SaleType (Retail/Wholesale per line) | Name/unit/price copied onto the line (our snapshot rule) |
| 8 | **Stock Movements** | Manual stock changes | Movement ID, date, type (`Stock In`, `Stock Out`, `Damage`), item, qty in, qty out, unit, handled by, timestamp | Reason type and staff on every movement |
| 9 | **Inventory Master** | Computed stock per item | Item, category, unit, cost, prices, reorder level, **Beginning stock** (manual), total in (purchases + movements), total out (sales + movements), current stock, stock value at cost, status (In stock / Low stock / Out of stock) | Stock = beginning + in − out; status from reorder level |
| 10 | **Purchases Log** | Deliveries from suppliers | Purchase ID (`PO-1001`), date, supplier, item, quantity in, unit cost, total cost, **Batch ID** | Each delivery is a cost batch |
| 11 | **Expenses Log** | Operating expenses | Expense ID, date, category (Rent, Utilities, Salaries, Transportation, Miscellaneous), description, amount, receipt/reference | |
| 12 | **Batch Inventory** | "Batch inventory & dynamic pricing engine" | Per purchase batch: date received, item, unit, batch cost, retail price, qty received, qty out (allocated **FIFO**: oldest batch is used up first), remaining, batch value, Active/Depleted; active batches A–Z; KPIs: active batches, units, inventory value, average margin | FIFO cost layers per delivery: rice and feed costs change with every delivery |

## 3. The POS web app (from the video)

- **Register screen** (`pos-register.png`): product **tiles with photos**, category chips (All / Rice /
  Feeds / Grocery), search box, each tile shows category, unit badge (kg, Sack, tray), stock, retail price
  and the wholesale rule ("Wholesale: ≥ 10 Sack (₱1150.00)").
- **Auto-wholesale**: banner *"Ang presyo ay kusa nang magiging Wholesale kapag naabot ang minimum threshold
  (dami/kilo)"*: the line price switches to wholesale automatically when the quantity reaches the product's
  threshold. Toggle **AUTO / RETAIL** vs **WHOLESALE ALL** (whole sale at wholesale price).
- **Cart** (`pos-cart.png`): line with quantity box, unit price per unit ("₱1800.00 / Sack"), remove;
  subtotal, **discount (₱ amount)**, total; **amount tendered** with quick buttons **+₱50 / +₱100 / +₱500 /
  +₱1000 / Exact**; change due; **VOID ALL**; **CHARGE & PRINT**.
- **Payment method** drop-down (Cash, Credit, GCash, Bank Transfer, Others) and **customer** drop-down
  (default *Walk-in Cash Customer*). A **credit sale** writes a `Debit (Utang)` line and any amount tendered
  is recorded as a *Downpayment / Partial cash received at POS* payment.
- **Receipt**: printed through the browser to an **80 mm** thermal printer ("POS-80"): store name, order
  number, date, customer, type (Retail | Cash), items, subtotal, discount, total, tendered, change, and the
  customer's outstanding balance on credit sales.
- **Products screen** (`products-list.png`): list with photo, category, cost, retail, wholesale, threshold,
  stock, status (Out of stock), edit/delete; **Add/Edit product** form: name, category, unit of measure,
  current stock, cost, retail, wholesale, wholesale threshold (qty/kilos), reorder level, photo (file or URL).
  Large photos failed with a "50,000 characters in a single cell" error.
- Sheet walkthrough (rest of the video): Dashboard period filter, Products, Credits & Payments with
  statement of account (`statement-of-account.png`), Customers, Sales, SalesItems, Stock Movements,
  Inventory Master beginning stock, Purchases Log, Batch Inventory, Expenses Log.

**Sample catalog in the video** (`products-sheet.png`), useful as seed/demo data shape:
Sinandomeng Regular (kg), Dinorado retail (kg), Jasmine Rice 25 kg (Sack), Sinandomeng 25 kg (Sack),
Dinorado 25 kg (Sack), NFA Rice 50 kg (Sack), Chick Booster 25 kg (Sack) and 1 kg (Pack), Piglet Mash /
Grower Pellets / Layer Mash 50 kg (Sack), Large Eggs (tray), Salted Eggs (Piece), Quail Eggs (Tray), Palm Oil
/ Soy Sauce / Vinegar 1 L (Bottle), Brown / White Sugar 1 kg (Pack). Prices ₱10–₱1,800, wholesale thresholds
5–10, reorder levels 5–50.

## 4. Weaknesses of the template we must not copy

1. **Sack and kilo are separate, unlinked products** ("Sinandomeng 25kg" Sack vs "Sinandomeng Regular Kg").
   Opening a sack to sell by the kilo is not recorded, so both stocks are wrong.
2. Everything is keyed by **product/customer name**; renaming breaks history. Rows can be edited or deleted;
   no audit trail, no immutability, no user sign-in, anyone with the link can sell.
3. **COGS uses today's product cost**, not the cost of the batch actually sold, while a separate sheet
   computes FIFO batches; the two disagree.
4. The dashboard showed **negative total utang (−₱19,700)**: payments larger than charges are not stopped or
   shown as customer credit (advance).
5. Discounts are a free peso amount with no approval or reason; voids are a manual "Void Reversal" line.
6. Online-only (Google account, Apps Script), browser printing, no barcode scanning, photos stored in cells.
7. No invoice numbering or BIR controls, receipt is not marked `NOT AN INVOICE`.
8. Wholesale threshold unit is ambiguous ("qty/kilos").

## 5. Mapping to UniversalPOS

| Need (from the reference) | Where it is in our plan | Status / gap |
|---|---|---|
| Business profile, tax classification, staff | Sprint 02 (business, users) and Sprint 03 (VAT setting) | Covered. Template default is **Non-VAT**; ours is VAT-registered until the owner says otherwise |
| Categories Rice / Feeds / Grocery | Sprint 03 categories | Covered (data) |
| Units Sack, Tray, Bundle, Dozen, Bottle, Can, Piece | Sprint 03 units (seeded PC, PACK, BOX, CASE, KG, G, L, ML) | **Gap (small):** seed SACK, TRAY, DOZEN, BUNDLE, BOTTLE, CAN too |
| **Sell rice/feeds by the sack and by the kilo from one stock** | Sprint 03 pack sizes (1 SACK = 25 KG) on a product with base unit KG; decimal quantities | Model exists; **gap:** POS must accept kilo entry (e.g. 2.5 kg) and the sack/kilo prices; Sprint 04 needs an **"open sack / repack" conversion** for stores that keep sack and loose rice as separate items |
| Retail + wholesale price, automatic from a quantity threshold, or "wholesale all" | Sprint 03 price lists (Default + store) | **Gap:** quantity price breaks per product unit (min qty → price, effective-dated) and a sale-level price mode (Retail / Wholesale). Add to Sprint 05 |
| Product photos on POS tiles, category chips | Not planned | **Gap:** optional product image (resized, stored as a local file, synced later) in Sprint 05 with the tile grid |
| Beginning stock, stock in/out, damage, reorder level, in/low/out status | Sprint 04 inventory (ledger, balances, receiving, adjustments, counts, low-stock list) | Covered; make sure adjustment reasons include **Damage/Spoilage** and opening balance |
| Purchases with supplier and unit cost per delivery (batch) | Sprint 04 receiving + Sprint 08 suppliers/POs | Covered; **decision:** costing method (see §6, question 2) |
| Cart, discount, tendered, quick-cash buttons, change, void all | Sprint 05 checkout | Covered; add **quick tender buttons** (+50/+100/+500/+1000/Exact) to the spec |
| Payment methods Cash, GCash, Bank transfer, Others | Sprint 05 (cash, e-wallet/card reference) | Covered |
| **Credit sale (utang) with downpayment, payments later, credit limit, statement of account, top debtors** | DATABASE.md has `customer_accounts`/`customer_transactions`; Sprint 06 has "customers" only | **Biggest gap:** no sprint builds customer credit. Recommended new sprint (§6) |
| Receipt on 80 mm with balance due on credit sales | Sprint 05 receipt (58/80 mm open question) | Covered; the video's store uses **80 mm**. Must print `NOT AN INVOICE…` until BIR registration |
| Expenses with categories and reference | Sprint 08 | Covered |
| Dashboard KPIs, top products, top debtors, inventory value, low stock, period filter | Sprint 08 on-device reports; Phase 8 portal | Covered; use §2 sheet 2 as the report list |
| Sale type, staff "handled by" on every record | Our records carry user, device, branch | Covered by design |

## 6. Roadmap changes (approved by the owner, Dec 12, 2026; in `docs/ARCHITECTURE.md` §8)

1. **Sprint 04 (inventory), add:** opening/beginning stock entry; adjustment reasons Damage/Spoilage,
   Stock in, Stock out; **open-sack / repack conversion** (one movement out of the sack item, one into the
   loose item, same transaction); record **unit cost per receipt as a cost lot** so FIFO or batch reports are
   possible later; seed units SACK, TRAY, DOZEN, BUNDLE, BOTTLE, CAN.
2. **Sprint 05 (checkout), add:** product tile grid with photo and category chips next to scan/search;
   kilo (decimal) entry for weight-sold items; **quantity price breaks** (auto-wholesale) and a
   **Wholesale-all** switch, with the price mode stored on the sale and each line; quick tender buttons;
   balance due on credit receipts.
3. **New Sprint 05b "Customers and credit (utang)"**, right after Sprint 05 and before the BIR sprint (bigasan
   stores use credit every day): customer list with credit limit; **charge to account** as a payment method
   with optional downpayment; limit check with manager override; customer payments (full/partial, any
   method) with a printed payment slip; append-only customer ledger (charges, payments, reversals; never
   negative without showing it as an advance); statement of account by date range; balances and aging;
   top debtors. Sprint 06 (BIR) then reuses these customers for buyer details and SC/PWD records.
4. **Sprint 08 reports:** start from the template's dashboard list: sales, COGS, gross profit, expenses, net
   profit, inventory value at cost, total receivables, low/zero stock, top 10 products, top debtors, sales by
   payment method, top expenses, with Today / Yesterday / 7 days / 30 days / custom filters.

### Open questions for the owner

1. Is the owner's business **VAT or non-VAT** registered? (Template defaults to Non-VAT; we default to VAT.)
2. Costing: keep the planned **weighted average** cost, or use **FIFO by delivery batch** like the template's
   Batch Inventory? Recommendation: record cost lots in Sprint 04 either way; use weighted average for COGS
   first and add FIFO as a setting if the owner wants batch margins.
3. Sack and loose rice: one product with units (SACK = 25 KG) or two products with an open-sack conversion?
   Recommendation: support both; one product with units is the default.
4. Credit: interest or penalties on overdue utang? Due dates/terms? (Template has none.)
5. Agrivet items such as vaccines and medicines: need **lot and expiry** tracking? (Template has none.)
6. Tax practitioner: invoice wording and series for **credit sales** and for **collection of utang**
   payments under RR 7-2024 (add to `docs/COMPLIANCE-PH.md` question list).
