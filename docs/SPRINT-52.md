# Sprint 52: Inventory value report

The owner, Jan 2, 2027, with a picture of the *Inventory Value* report of another POS: "add this to app in all platform", "make this as your reference". So the columns and
their three groups are the ones of that picture, in our colours and words, on the owner portal and in the app for Windows, Android phones and the Z108.

On top of docs/SPRINT-50.md. Sprint 51 (expiration dates) is built beside it. No version change here: the app version is set when both are joined. Change class: **minor**
(a report; nothing that is printed for a sale changes). **No migration, no new package, no database right.** Server and app in either order.

## Columns

| Group | Column | What it is |
|---|---|---|
| | Product, Status | "Out of stock" at zero or below |
| System inventory | Beginning | Stock at the start of the first day |
| | Add | Opening stock, deliveries, goods from another branch or service, added by hand, opened sacks |
| | Sold | Sold, or used in a dish that was sold; voided sales are off |
| | Out / return | Everything else: damaged, expired, own use and sent away (minus), returned by a customer (plus) |
| | Ending | Beginning + add - sold + out/return |
| Actual count | Actual | The stock going by the counts of these dates; a dash when it was not counted |
| | Variance | What the counts corrected |
| Value | Cost / unit | Average cost at the end of the last day; "No cost" when none is known |
| | Value | What was really in stock at the end (actual, or ending when not counted) × that cost |

- The figures start from the stock of now and go back through the stock changes, so a report up to today always agrees with the *Stock* page.
- For earlier dates the average cost of then is worked out again from the history, by the rule the counters and the server use (`StockBalance.AverageAfter`).
- Each service has its own stock only (docs/SPRINT-39.md). The whole business adds them up; the cost is then the average of all of them.
- Stock below zero has a value below zero, as in *Stock on hand and value*.
- An item that is not sold any more, or not in this branch, shows only with stock or changes.
- In the app, somebody without "See product costs and stock value" gets the quantities only.
- The list can be narrowed: with changes, counted, out of stock, no cost; by name or SKU; on the portal also by category and branch.

## How it works

- `InventoryValue.Build` (Application/Reports) is the one calculation. The app reads from SQLite (`ReportQueries.InventoryAsync`), the portal from PostgreSQL
  (`PortalInventoryQueries`).
- A count that was right leaves no stock change. `inventory.document.posted` now has `counted`, the ids of the items on a count sheet. Counts uploaded by an older app
  show on the portal only where they differed; a counter reads its own count sheets.
- Counts made on another counter show in the app where they differed, as its stock changes come through the sync.
- Portal: `/inventory` and `/inventory.csv`, 100 items on a page. Not part of a support visit: the provider's read-only login may not read stock balances.
- App: `InventoryValuePage`. A table from 940 wide; below that a card per item with the same three groups.

Tests: `InventoryValuePersistenceTests` (real deliveries, sales, voids, corrections, transfers, counts, an earlier day, no right to see costs) and
`PortalManagementPagesTests.Inventory`. The screens were drawn with made-up data at computer, phone and Z108 size. Not tried on a real device or printer.
