# Sprint 08 — Suppliers, purchases, expenses and on-device reports

Goal: the owner knows **what they bought, what they spent and what they earned** without leaving the app.
Deliveries come from a **supplier list** (with what the store still owes each supplier), **expenses** are recorded
by category (including the "expense" cash-outs from Sprint 07), and the device shows the **owner's dashboard and
reports**: sales, cost of goods sold, gross and net profit, inventory value, receivables, top products, top debtors,
sales by payment method and top expenses, for Today / Yesterday / 7 days / 30 days / a custom period. The BIR
**backend reports** and the monthly **sales export per machine** come from the same data.

This is roadmap **Phase 9a** (`docs/ARCHITECTURE.md` §8, row 9). It follows the owner's main reference
(`docs/REFERENCE-BIGASAN-AGRIVET.md` §2 sheets 2, 10, 11 and §6 item 4): the spreadsheet's Dashboard, Purchases Log
and Expenses Log. It builds on Sprint 04 (deliveries, cost lots, weighted-average cost), Sprint 05 (cost snapshot on
every sale line), Sprint 05b (utang), Sprint 06 (terminal totals, e-journal) and Sprint 07 (shifts, cash outs).

**Not in this sprint:** backup/restore and hardening (Sprint 09), double-entry accounting and payroll (Phase 9b),
reports across stores and devices (needs sync; the server phase and the portal), supplier returns (a damage
adjustment covers it for now), charts that need a chart library (the dashboard uses tiles, bars drawn with plain
MAUI shapes and tables; no new package).

## Status

**Approved Dec 13, 2026 with all defaults** (POs, supplier payables, managers record expenses, weighted-average cost
for profit, profit for the Owner and Admin roles only, monthly CSV export including zero-sales months). **Built Dec 13**
(app 0.9.0 (9), migration `S8_SuppliersExpenses`, permissions catalogue 8); **first PC test passed Dec 13** (more testing with real users to follow)
and the Z108 (task 7). Standing rule: no paid tools or subscriptions.

## Design summary

| Area | Design |
|---|---|
| Suppliers | Code (`S0001` …), name, contact person, phone, address, TIN (encrypted like other TINs), terms in days, notes, status Active / Inactive. Shared master data (replicates later like products). CSV import/export. Deliveries pick a supplier from the list instead of free text (old free-text deliveries keep their text). |
| Purchase orders | Optional step before a delivery (question 1): draft → ordered → partly received → received / cancelled. Lines: product, unit, quantity, expected cost. **Receive** turns the open quantities into a Delivery stock document (still the only thing that changes stock), so receiving keeps the Sprint 04 rules (cost lot per line, weighted average). A delivery without a PO still works. PO numbers `PO-0001`. Prints/shares as text to send the supplier. |
| What the store owes suppliers | Each posted delivery can be **paid now** (cash from the drawer, GCash, bank …) or **on terms** (question 2). An append-only **supplier ledger** like the customer ledger: delivery (+), payment (−), reversal; balance, due date from terms, aging, "due this week" list. Paying from the drawer records a Sprint 07 cash out (manager) in the same transaction. |
| Expenses | Date, category, description, amount, paid from (drawer / outside the drawer: owner's pocket, bank, GCash), reference (OR number), optional photo of the receipt (stored like product photos). Categories are settings (default: Rent, Utilities, Salaries, Transportation, Supplies, Repairs, Miscellaneous). An **expense paid from the drawer** creates the Sprint 07 cash out in the same transaction; the "Expense" cash outs already recorded in Sprint 07 show in the expense list as category "Uncategorised" until a manager categorises them. Expenses are corrected by a void (reason, approval), never edited after saving. |
| Owner dashboard | Period filter: Today, Yesterday, Last 7 days, Last 30 days, This month, Custom. Tiles: **sales (net)**, **cost of goods sold**, **gross profit and margin**, **expenses**, **net profit** (gross profit − expenses), **inventory value at cost**, **receivables (utang)**, **owed to suppliers**, low / out-of-stock count. Tables: **top 10 products** (quantity, sales, profit), **top debtors**, **sales by payment method**, **top expenses by category**, sales by day (simple bars). Every tile opens its report. |
| Reports | Sales (by day, by product, by category, by cashier, by payment method, discounts, voids and returns), Profit (by product and category, with cost from each sale line's snapshot, returns netted), Stock (on hand and value at cost, low stock, movements by product and reason, slow movers: no sale in N days), Cash (shifts with over/short, cash in/out, no-sale opens), Customers (balances, aging, collections), Suppliers (balances, aging, purchases by supplier and product), Expenses (by category and period). Each: on screen, CSV export, and a printable summary on the receipt printer. |
| How profit is computed | Cost of goods sold = sum of the sale lines' cost snapshots (weighted average at the time of sale) − cost of returned quantities (question 4). Net sales are VAT-exclusive for profit when the store is VAT-registered (the VAT is not income); the report says which. Non-stock items have zero cost. |
| BIR backend reports | Sales summary by tax type (vatable, VAT, exempt, zero-rated) and transaction type; special-discount report per beneficiary type (from the Sprint 06 register); void report, return/refund report, reprint report — each by period, from the series and the e-journal, exportable TXT/CSV (COMPLIANCE-PH §2). |
| Monthly sales export | Per terminal (MIN) and month, **including months with no sales**: totals per day from the Z-readings (beginning/ending series, grand totals, vatable, VAT, exempt, zero-rated, discounts, voids, returns, net). CSV and text. The exact format and channel go to the tax-practitioner questions (question 6). |
| Who sees what | Cashiers: their own sales today (as now). Managers: all reports except profit and cost; Owner and Admin roles: everything, including profit, costs and the dashboard (question 5). Exports need `reports.export`. |
| Permissions | New (catalogue version 8): `suppliers.view` (Cashier, Manager), `suppliers.manage` (Manager), `purchases.manage` (Manager), `suppliers.pay` (approvable; Manager), `expenses.record` (Manager; Cashier optional), `expenses.void` (approvable; Manager), `reports.view` (Manager), `reports.profit` (Owner and Admin only), `reports.export` (Manager), `bir.reports` (Manager). Upgraded installs get them once. |
| Speed | Dashboard for 30 days of a busy store (30,000 sales, 20,000 products) under 2 s; any single report under 3 s; supplier and expense lists with 5,000 rows search under 300 ms. Reports are read-only SQL queries over indexed columns (no new summary tables unless a speed test fails). |

### Database changes (SQLite migration `S8_SuppliersExpenses`, additive)

`suppliers` (code, name, contact, phone, address, `tin_encrypted`, terms days, notes, status, row version) ·
`stock_documents.supplier_id` (nullable; the old `supplier` text stays) and `purchase_order_id` ·
`purchase_orders` (number, supplier, status, ordered/expected dates, notes, created/approved by) +
`purchase_order_lines` (product, unit, quantity ordered, quantity received, expected unit cost) ·
`supplier_accounts` (supplier, branch, balance projection, row version) + `supplier_transactions` (append-only:
Delivery / Payment / Reversal, amount, balance after, method, reference, document, cash movement, due date, user,
approved by) · `expenses` (number `EXP-…`, date, category code and name snapshot, description, amount, paid from,
payment method, reference, photo file, cash movement id, status Recorded / Voided, voided by/at, reason) ·
expense categories and report settings in `business_settings` (keys `expenses`, `reports`) · indexes for report
queries (`sales(branch_id, completed_at)`, `sale_lines(product_id)`, `stock_movements(product_id, occurred_at)`).

Outbox events: `supplier.*`, `purchase_order.*`, `supplier_transaction.posted`, `expense.recorded`, `expense.voided`.

### Affected projects

Domain (supplier, purchase order, supplier account ledger, expense), Application (supplier, PO and receiving
handlers; supplier payments and drawer cash out in one unit of work; expense handler; report queries and the
dashboard; BIR backend reports; monthly export; permissions v8 and the one-time upgrade), Infrastructure.Sqlite
(configurations, migration, report SQL), App (Suppliers, Supplier, Purchase orders, Expenses, Dashboard, Reports,
BIR reports screens; supplier picker on deliveries; Home buttons and an owner tile row). No new NuGet packages.

### Expected behaviour

- A delivery picks "Rice Mill Inc." from the list, ₱25,000 on 30-day terms: stock and cost lots as before, the
  supplier's balance becomes ₱25,000 due in 30 days; paying ₱10,000 in cash from the drawer (manager) lowers it to
  ₱15,000 and shows as a cash out on the X-reading.
- A ₱350 tricycle fare paid from the drawer, category Transportation, appears under Expenses, on the X-reading as a
  cash out, and lowers net profit for that day.
- Today's dashboard: net sales ₱18,400, COGS ₱15,100, gross profit ₱3,300 (17.9 %), expenses ₱350, net profit
  ₱2,950, inventory value at cost, utang total, owed to suppliers, top 10 products.
- The monthly export for a month with no sales still produces a file with zero totals.

## As built

- **Numbers.** Suppliers `S0001` …; purchase orders, supplier payments and expenses use the device numberer like
  the other documents: `PO-<device>-000012`, `SPY-<device>-…`, `EXP-<device>-…`.
- **Supplier ledger.** `SupplierAccount.Post` writes each line with its balance after, so the balance never drifts.
  Deliveries on terms add to the balance; payments and adjustments lower or raise it; a payment is cancelled by a
  reversal line (manager), never edited. Paying more than the balance is allowed and shows as a credit with the supplier.
- **Paid from the drawer.** A supplier payment or an expense marked "from drawer" writes a cash out in the same
  transaction (needs an open shift and enough expected cash); if anything fails, nothing is saved. Payments by
  GCash, bank and so on write no cash out. Only drawer payments and drawer expenses of the current shift can be voided
  (the reversal is a cash in on the same shift); others are corrected with an adjustment.
- **Deliveries.** The delivery screen picks a supplier from the list (or "Not listed", which keeps the free text)
  and asks "Paid now" (method, from drawer, reference) or on terms. Receiving a PO opens a delivery pre-filled with
  the open quantities; posting it updates what the PO has received.
- **Expenses.** Categories live in `business_settings` (key `expenses`) and can be added or hidden. The Sprint 07
  "expense" cash outs show as uncategorised until a manager assigns a category.
- **Profit.** Cost of goods sold = the weighted-average cost recorded on each sale line, less returned cost. Each
  sale stores its `cost_total`, so the dashboard does not add up lines (backfilled for old sales by the migration).
  Profit and cost show only with `reports.profit` (Owner and Admin).
- **Speed.** SQLite cache raised to 16 MB. With 30,000 sales the 30-day dashboard runs in about 0.6 s on the CI
  machine (limit 2 s) and every report under 3 s.
- **BIR reports.** Sales summary by tax per day (with voids and returns), special discounts by type, voids, returns
  and reprints, each exportable to CSV. The monthly export has one row per day of the month from the Z-readings
  (MIN, Z-counter, beginning and ending numbers and grand totals, sales, discounts, VAT breakdown, voids, returns,
  net); days without a Z show zeros; MIN shows `NOT REGISTERED` until the terminal is registered. Exports are audited.

## How to test on the PC (task 6)

```powershell
cd C:\dev\GenPOS; git checkout claude/project-thread-tv2ygc; git pull
dotnet build src/Clients/UniversalPOS.App -f net10.0-windows10.0.19041.0
dotnet build src/Clients/UniversalPOS.App -f net10.0-windows10.0.19041.0 -t:Run
```

1. The header shows 0.9.0. Sign in as the owner; Home has a **Today** tile and a **Business** card.
2. **Suppliers** → add two suppliers (one with 30 days terms). Export the list to CSV and import it back.
3. Open a supplier → **New purchase order**: rice 10 sacks at the expected cost → **Mark ordered**.
4. **Receive** → the delivery opens with 10 sacks; change it to 6, leave it **on terms**, post. The PO shows
   "Partly received"; the supplier balance is 6 × cost; stock went up by 6 sacks.
5. Open a shift. On the supplier, **Pay** part of the balance **from drawer**: a slip prints (preview) and the
   cash drawer screen shows the cash out. Try paying more than the drawer holds: it is refused and nothing is saved.
6. Make a second delivery from the other supplier marked **Paid now** with GCash and a reference.
7. **Expenses** → record one from the drawer (e.g. Electricity) and one paid by bank. Void the drawer one (manager).
   Categorise any old "expense" cash outs from Sprint 07.
8. Sell for a while (include a discount, a utang sale and a return). **Dashboard** → Today: check sales, cost,
   gross profit, expenses and net profit against a hand calculation. Sign in as a cashier or manager: no profit or cost
   is shown.
9. **Reports** → try each report, a custom period, **Export CSV** and **Print summary**.
10. Take the Z-reading, then **BIR reports**: sales summary by tax, special discounts, voids, returns, reprints;
    **Monthly export** for this month (one row per day). Check the CSV opens in Excel.

## Tasks

- [x] 1. **Domain.** Supplier, purchase order (status rules, receive quantities), supplier account ledger (balance
        after, no drift, reversals), expense (void only). Unit tests.
- [x] 2. **Application.** Supplier CRUD and CSV; PO create/send/receive into a Delivery; supplier payments (drawer
        cash out in the same unit of work); expenses (drawer cash out; categorise the Sprint 07 expense cash outs);
        report queries, dashboard, BIR backend reports, monthly export; permissions v8 and upgrade. Unit tests.
- [x] 3. **Infrastructure.Sqlite.** Configurations, migration `S8_SuppliersExpenses`; upgrade test from S7 (old
        deliveries keep their supplier text, old expense cash outs listed); report totals equal the terminal totals
        and the ledgers; rollback test (a failed supplier payment writes no cash out); speed tests.
- [x] 4. **App screens (0.9.0).** Suppliers list/edit with balances; supplier picker and "paid now / on terms" on
        deliveries; Purchase orders; Expenses (record, photo, void); Dashboard with period filter; Reports with CSV
        export and print; BIR reports and monthly export; Home buttons.
- [x] 5. **Tests and build.** Unit and integration tests; view models compile-checked; CI green.
- [x] 6. **Run on the owner's PC.** Add two suppliers; PO for rice, receive part of it on terms; pay part from the
        drawer; record two expenses (one from the drawer); sell for a day; check the dashboard and the profit report
        against a hand calculation; export a report CSV; BIR reports; monthly export.
- [ ] 7. **Z108 (next branch visit).** Dashboard and reports on the portrait screen; report print on the built-in
        printer.
- [x] 8. Docs: `DATABASE.md` S8 marks, `CHANGELOG.md` 0.9.0 (minor), `COMPLIANCE-PH.md` status, files changed.

## Acceptance criteria (all must pass before Sprint 09)

- Build 0 warnings / 0 errors, all tests pass, CI green.
- A device upgraded from Sprint 07 keeps all its data; new permissions are added once.
- Supplier balances always equal the sum of their ledger lines; nothing is edited or deleted, only reversed.
- A supplier payment or expense paid from the drawer and its cash out are saved together or not at all.
- Dashboard and report totals equal the underlying records (sales and terminal totals, sale-line costs, ledgers,
  expenses), proven by tests; profit and cost are hidden from users without `reports.profit`.
- BIR backend reports and the monthly export reconcile with the Z-readings and the e-journal.

## Open questions for the owner

Defaults are used if you approve without answering.

1. **Purchase orders:** build the PO step (order → receive against it), or only suppliers on deliveries for now?
   Default: **build POs**, optional per delivery.
2. **Buying on terms:** track what the store owes each supplier (payables, due dates, payments)? Default: **yes**.
3. **Expenses by cashiers:** may cashiers record expenses paid from the drawer, or managers only? Default:
   **managers only** (a cashier asks a manager, same as a cash out).
4. **Cost for profit:** weighted average cost at the time of sale (what the app already records), or FIFO by
   delivery batch like the spreadsheet's Batch Inventory? Default: **weighted average** for profit; a batch report
   shows each delivery's remaining quantity and value FIFO-style for information.
5. **Who sees profit:** the Owner and Admin roles only, or managers too? Default: **Owner and Admin only**; managers see sales, stock,
   cash and expense reports without costs.
6. **Monthly sales export:** CSV per terminal per month with daily rows from the Z-readings, zero-sales months
   included? Default: **yes**; the exact BIR format and where to submit it go to the tax-practitioner questions.
