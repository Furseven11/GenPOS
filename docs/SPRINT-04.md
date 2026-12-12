# Sprint 04 — Inventory: stock ledger, deliveries, adjustments and counts

Goal: the store knows **how much of each product it has and what it cost, on the device, with no
internet**. Staff enter opening stock, record deliveries with their cost, write off damage and spoilage,
open a sack to sell loose rice or feed, and count the shelves. Every change is a line in an append-only stock
ledger. Stock on hand, stock value and a low-stock list are always up to date.

This is roadmap **Phase 3b** (`docs/ARCHITECTURE.md` §8). The bigasan/agrivet additions come from
`docs/REFERENCE-BIGASAN-AGRIVET.md` §6 item 1, which the owner approved. Selling (stock out on sale) comes in
Sprint 05 and uses the ledger built here.

**Not in this sprint:** selling and receipts (Sprint 05); supplier records, purchase orders and supplier
invoices (Sprint 08; this sprint stores the supplier as free text on the delivery); stock transfers between
stores (Phase 7, needs sync); lot/expiry tracking (open question 5); reports beyond stock on hand, stock value
and low stock (Sprint 08).

## Status

Approved by the owner with the default answers (Dec 12, 2026): sell below zero with a warning (Sprint 05),
weighted average with cost lots kept, rice as one KG product with a SACK pack size, free-text supplier, no
lot/expiry, costs for owner/admin/manager only. Built Dec 12 on PR 3's branch (tasks 1–7 and 10). **Accepted on the
owner's Windows PC (Dec 12):** opening stock, delivery and average cost, damage adjustment, count, reorder level,
reversal and the cashier check all work. The Z108 check (task 9) stays open for the next branch visit. Standing rule:
no paid tools or subscriptions.

### As built (differences from the plan)

- **Tables:** count lines are kept in `stock_document_lines` (expected and counted columns) and the reorder level
  in `stock_balances`, so there is no separate `stock_count_lines` or `product_stock_settings` table.
- **Outbox:** one event per posted document (`inventory.document.posted`, with its movements) and
  `inventory.reorder_level.set`, instead of one event name per document type.
- **Opening stock** is entered on the same document screen as deliveries (Documents → Opening stock), or with the
  CSV columns. The app refuses opening stock for an item that already has movements; use an adjustment then.
- **Low stock** is a filter on the Stock on hand screen (Low, Out, Low or out) rather than a separate screen.
- **Open sack** asks for both quantities; when both items use the same base unit it suggests the output
  quantity (1 SACK of 25 KG → 25), which you can change for a sack that weighs 24.8 kg.
- **CSV stock columns** run as a second all-or-nothing step after the catalog part (see `docs/CATALOG-CSV.md`),
  and re-importing the same file never takes opening stock twice.
- **Saving a document** creates, saves and posts in one step, so a cashier with a manager's approval needs only
  one PIN entry per document.
- **Speed:** the stock list is filtered, counted and paged inside SQLite. The test with 20,000 items and 200,000
  movements runs in about 130 ms on the build server (target 300 ms); the Z108 check will confirm on the device.

### How to test on the PC (task 8)

1. `git pull`, rebuild and run the Windows app. Startup backs up the database, adds the inventory tables, the new
   units (SACK, TRAY, ...) and the inventory permissions. Version shows 0.4.0.
2. Products: make a rice item with base unit **KG** and a **SACK** pack size of 25, plus a few stock items.
   Optional for open sack: one item "rice sack" with base unit SACK and one "rice loose" with base unit KG.
3. Home → **Deliveries, adjustments and counts** → **Opening stock**: add about 10 items with quantity and cost,
   **Post**. Check Home → **Stock on hand** shows them, e.g. "4 SACK (100 KG)".
4. **Delivery**: supplier, reference, rice 2 SACK at a different cost, Post. Open the rice item: the average
   cost moved between the two costs; the history shows both documents.
5. **Adjustment**: reason Damaged, take out 3 KG, Post. Try taking out more than is on hand: it is refused.
6. **Open sack / repack**: 1 SACK of the sack item → 25 KG of the loose item, Post. Both items change and the
   loose item gets the sack's cost.
7. **Start a stock count** (try **Blind**): type a few counted quantities, Post differences. Only the counted
   items with a difference change.
8. Stock on hand → set a **reorder level** on one item above its stock; the filter **Low stock** lists it.
9. Open a posted delivery from the documents list → **Reverse this document**; stock goes back.
10. Sign in as a cashier: Stock on hand shows quantities without costs; an adjustment asks for a manager's PIN.
11. Optional: import a CSV with the `opening_qty`, `opening_cost` and `reorder_level` columns (example in
    `docs/CATALOG-CSV.md`).

## Design summary

| Area | Design |
|---|---|
| Which products | Only products of type **Stock** have stock. Non-stock items and services are never counted. |
| Ledger | `stock_movements` is append-only and is the source of truth. One row per product per change: store, product, quantity in **base units** (a positive or negative delta), the unit and quantity as entered (e.g. 2 SACK), unit cost, movement type, reason, the document it belongs to, user, device, `occurred_at`. Rows are never edited or deleted. A mistake is fixed with a new, opposite movement that references the original. |
| Balances | `stock_balances` (store + product): on hand, average unit cost, stock value. Updated in the **same transaction** as the movement. A rebuild check recomputes balances from the ledger and must match. |
| Movement types | `Opening`, `Receipt` (delivery), `AdjustmentIn` / `AdjustmentOut` (with a reason: found, damage, spoilage, expired, theft/loss, own use, other), `ConversionOut` / `ConversionIn` (open sack / repack), `CountVariance`, and later `Sale` / `Return` (Sprint 05). |
| Opening stock | Per product and store: quantity and unit cost. Allowed while the product has no movements yet at this store; after that, use an adjustment. Bulk entry on one screen, or through a CSV column. |
| Deliveries | A **delivery** document with date, supplier name (free text), reference (DR/invoice number) and lines (product, unit, quantity, unit cost). Posting creates a `Receipt` movement and a **cost lot** per line (quantity received, unit cost, date). Posted deliveries are immutable; a wrong delivery is reversed and entered again. |
| Costing | **Weighted average** per product and store is the cost used for stock value and, from Sprint 05, for cost of goods sold. Cost lots are stored anyway, so FIFO batch reports can be added later as a setting (open question 2). |
| Damage / spoilage / other adjustments | An adjustment document with a reason and lines. Write-offs use the current average cost. Needs `inventory.adjust` (manager approval for cashiers). |
| Open sack / repack | A **conversion** document: e.g. 1 SACK of "Sinandomeng 25 kg" out → 25 KG of "Sinandomeng (loose)" in. Both movements are in one transaction, and the cost moves with the stock: the cost of the output equals the cost of the input. The output quantity can differ from the nominal amount (a sack that weighs 24.8 kg); the difference is shown. If rice is set up as **one product** with base unit KG and a SACK pack size, no conversion is needed: selling by the kilo and by the sack both come out of the same stock. |
| Stock counts | A count document for the whole store or one category: the app records the expected quantity when the count starts, staff enter counted quantities (by scan or search), the screen shows the variance, and posting writes `CountVariance` movements. "Blind count" option hides expected quantities from the counter. |
| Negative stock | Adjustments, conversions and counts never take stock below zero. Sales (Sprint 05) may go below zero with a warning, so a till never stops selling (open question 1). |
| Reorder level | Per product and store. Status **In stock / Low / Out** from the reorder level. Low-stock list screen. |
| Units | Seed SACK, TRAY, DOZEN, BUNDLE, BOTTLE, CAN for new and upgraded installs (same seeding as Sprint 03). |
| Permissions | New keys: `inventory.view` (stock on hand, history), `inventory.receive` (deliveries, opening stock), `inventory.adjust` (adjustments, conversions; approvable), `inventory.count` (counts; posting variances is approvable), `inventory.costs.view` (see costs and stock value). Defaults: Admin and Manager all; Cashier `inventory.view` only. Existing installs get the new keys once (the Sprint 03 permission upgrade). |
| Sync readiness | Every posted document writes its outbox events in the same transaction (`inventory.movement.posted`, `inventory.delivery.posted`, ...). Movements are append-only, so devices never conflict. Each store keeps its own stock. |
| Audit | Every posted document, reversal and opening-stock entry has an audit entry with the user and any approving manager. |

### Database changes (SQLite migration `S4_Inventory`, additive)

`stock_movements`, `stock_balances`, `stock_documents` (type, number per device, status Draft→Posted,
supplier text, reference, reason, posted_at, posted_by) + `stock_document_lines`, `cost_lots`,
`stock_count_lines` (expected, counted), `product_stock_settings` (store, product, reorder level). Indexes:
(branch, product, occurred_at) on movements; unique (branch, product) on balances. Draft documents can be
edited or deleted; posted ones cannot. Quantities and money are scaled integers on SQLite, as in Sprint 03.

### Affected projects

Domain (stock movement, balance, documents, costing rules), Application (use cases, permissions, queries),
Infrastructure.Sqlite (configurations, repositories, migration), App (screens), tests. No new NuGet packages
expected.

## Tasks

- [x] 1. **Domain.** `StockMovement` (immutable), `StockBalance` with weighted-average costing, `StockDocument`
        (delivery, adjustment, conversion, count) with Draft→Posted and reversal, `CostLot`, reorder status.
        Unit tests for every rule (average cost, no negative stock on adjustments, conversion cost transfer,
        reversal).
- [x] 2. **Application.** Opening stock, deliveries, adjustments, conversions, counts (start, enter, post),
        reversals; queries for stock on hand (search, category, status), product history, low stock, stock
        value. Each command checks its permission and writes movements, balances, outbox and audit in one unit
        of work.
- [x] 3. **Configuration.** Seed the new units; new permissions and the one-time upgrade for system roles;
        document numbering per device (e.g. `DLV-<device>-000123`), separate from invoice series.
- [x] 4. **Infrastructure.Sqlite.** Configurations, repositories, migration `S4_Inventory`; upgrade test from S3;
        balance rebuild check; performance test (20,000 products, 200,000 movements: stock on hand list and
        product history under 300 ms).
- [x] 5. **App screens:**
        - **Stock on hand**: search/scan, category filter, In stock / Low / Out filter, quantity in the base
          unit and the largest pack ("3 SACK + 12 KG"), value for users with `inventory.costs.view`.
        - **Product stock**: history of movements with document links, reorder level.
        - **Opening stock**: list of products without stock movements, quantity + cost per row.
        - **Delivery**: supplier, reference, lines by scan/search with unit and cost, total, post.
        - **Adjustment**: reason, lines, post (approval prompt for cashiers).
        - **Open sack / repack**: from product + unit + quantity → to product + unit + quantity, cost shown.
        - **Stock count**: start (all or category), enter counts by scan, variance list, post.
        - **Low stock** list. Home gets an **Inventory** section.
- [x] 6. **CSV.** Optional `opening_qty`, `opening_cost` and `reorder_level` columns in the catalog import
        (opening stock only for products without movements).
- [x] 7. **Tests and build.** Unit tests for the rules, integration tests on SQLite (migration, balances match
        the ledger, rollback writes nothing), view models compile-checked; CI green.
- [x] 8. **Run on the owner's PC.** Opening stock for 10 products, one delivery at a new cost (check the
        average), one damage write-off, open one sack into loose kilos, one count with a variance, low-stock
        list.
- [ ] 9. **Z108 (next branch visit).** Same checks with the built-in scanner.
- [x] 10. Docs: `DATABASE.md` S4 marks, `CHANGELOG.md` 0.4.0 (minor), CSV columns in `CATALOG-CSV.md`, files changed.

## Acceptance criteria (all must pass before Sprint 05)

- Build 0 warnings / 0 errors, all tests pass, CI green.
- A device upgraded from Sprint 03 keeps all its data; new units and permissions are added once.
- Every stock change is an append-only movement written with its balance update, outbox event and audit
  entry in one transaction; a failure writes nothing (proven by tests).
- Balances rebuilt from the ledger equal the stored balances.
- Weighted-average cost is correct after deliveries at different costs; conversions carry cost from input to
  output; write-offs use the current average (proven by tests).
- Adjustments, conversions and counts cannot make stock negative.
- A cashier can view stock but cannot receive, adjust or count without the right permission or a manager's
  approval.
- Opening a sack moves stock from the sack item to the loose item in one step, and both balances are right.

## Open questions for the owner

Defaults are used if you approve without answering.

1. **Selling below zero:** when the system shows 0 but there is stock on the shelf, should a sale still go
   through with a warning? Default: **yes, warn and allow** (the till never blocks a customer); the count fixes
   it later.
2. **Costing:** weighted average (default) or FIFO by delivery batch, like the tracker's Batch Inventory? Cost
   lots are recorded either way, so FIFO can be added later.
3. **Rice set-up:** one product with base unit KG and a SACK pack size (default: no conversion needed), or
   separate sack and loose items with "open sack"? Both will work; this decides the example data and the
   screen order.
4. **Suppliers:** free-text supplier name on deliveries now and a proper supplier list in Sprint 08 (default),
   or the supplier list now?
5. **Agrivet medicines and vaccines:** do you need lot numbers and expiry dates? Default: not in this sprint.
6. **Who sees costs:** owner, admin and manager only (default), or cashiers too?
