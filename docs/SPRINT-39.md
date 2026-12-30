# Sprint 39: every service has its own modules, stock and prices

Asked for by the owner on Dec 29, 2026: every service (Store, Carinderia, Fast food & café, Computers & gadgets) gets its own Products, Categories,
Receiving, Stock, Sales and Reports, so clients are not confused. App **0.42.0 (53)** and server. Built on docs/SPRINT-38.md. Change class: **minor** (no change to
receipts, series, totals or tax). Migration `S39_ServiceStock` in both databases, new database rights (`db-roles.sql`). No new package.

## Decided by the owner

- **Separate stock per service.** A Coke in the Store has to be moved to the Carinderia before the Carinderia has it.
- **"Also used in"** ticks when adding a product, for the other services that use it.
- **A price per service.** Set while the product is open in the Store it is the Store's; set while open in the Carinderia, the Carinderia's.
- Default of ours, not the owner's words: a service without its own price uses the product's first price.

## What the owner sees

| Where | In each service | Whole business |
|---|---|---|
| Portal | Products, Categories (Brands as a button), Receive delivery, Stock, Serial numbers (gadgets), Transfers, Sales, Reports | All sales, Customers & utang, Suppliers, Staff, All reports |
| Counter app | Products, Categories, Receive, Stock, Orders (not in the Store), Sales, Reports, Settings | All sales, Customers & utang, Cash drawer, Suppliers, Expenses, All reports, App settings |

- On phones *Manage* opens one service at a time, its modules as buttons. With one service on there are no ticks, no "other services" and no *All sales*.
- Stock lists show what the other services have: "In other services: Store 36 PC".
- *Move to another service* (app: Stock, or the product; portal: Transfers) shows what both have before and after. It counts at once.

## Rules

- A product, its barcodes and pack sizes are entered once. Stock, average cost, low-stock level and history are per branch **and** service.
- A sale takes from the service that sells: dine-in, take-out and delivery orders from the Carinderia, the café screen from Fast food & café, ingredients of a
  recipe too. The Sell screen of goods takes from the Store, or from Computers & gadgets for an item only used there. Selling at zero stays allowed, as before.
- A product sold in a service it is not ticked for takes from its first service.
- A delivery in a service ticks the item there. A tick can be removed only when that service has none left.
- A transfer to another branch arrives in the same service there.
- A move between services can't be reversed; move it back. The cost goes along. More than there is can't be moved.
- The first price of a unit counts for every service until one sets its own. After that a price typed in a service is that service's only. A price for one branch
  still goes before the price for all branches of the same service.
- Quantity prices belong to the product's first service. Another service uses them only while it has no price of its own.
- A category belongs to the services that use it or made it. The same name made in a second service becomes one category for both.
- A receipt with goods of two services shows in both Sales lists, each with its own part. *All sales* shows it once. Sales lists are before returns.

## Existing stock at the update

Nothing has to be counted again. An item used in one service keeps all its stock there. An item used in several starts with all of it in the Store, or in its first
service that is on when the Store is off. Totals and history stay the same; the owner moves goods from there.

## Limits

- Serial numbers are per branch, not per service.
- The product file (CSV) works on the first price and the stock of the first service (docs/CATALOG-CSV.md).
- Move the stock out before switching a service off: what is left shows only under "In other services" and in the whole-business totals.
- A counter does not download the documents of other counters, so its history says "Sent to another branch or service" for a move made elsewhere.

## Installing

1. Backup, then the **server** first (migration and `db-roles.sql`).
2. Then **every counter of a branch on the same day**. An older app keeps selling and its changes are taken into the product's first service, but it can't show
   stock per service and stops at stock changes it does not know ("Update the app").
3. The app backs its database up before the migration, as always, and downloads the stock of the other counters once more.

## On phones (owner's review, Dec 30, 2026)

The owner approved the screens and asked for improvement on phones. The tools of a service are in two rows of four instead of a strip that slid off the screen.
Cards, tiles and buttons that wrap use `EvenGrid` (columns of the same width that reach both edges); don't use a `FlexLayout` with a negative margin for that,
it leaves the right side short. Stock actions are `ActionTile`s. Amounts stand apart from numbers and counts, so they never break in two.

## Test after the update

1. Stock of the Store: the numbers are the ones from before.
2. Store, Products, Coke: tick Carinderia. In the Carinderia it shows 0 and the same price.
3. Store, Stock, *Move to another service*: 12 to the Carinderia. The Store has 12 less, the Carinderia 12.
4. Open Coke in the Carinderia and change the price. The Store's price stays.
5. Sell one in each. Each service's stock goes down by one, and each Sales list shows its own.
6. The same numbers on the portal after a sync.

## How it works

`BusinessArea` is part of the key of `stock_movements`, `stock_balances` and `stock_levels`; `ServiceRules` (Domain) says which service a sale, delivery or
price belongs to, for counter, server and portal. The server's service is final: a device downloads its stock again once and takes it over. A row from an older
app has no service; the server gives it the one of the entry it reverses, else the product's first. Prices per service are price lists with a service, with their
own sync kinds, so older apps don't mistake them for the normal price. A move is a `ServiceTransfer` stock document (number `SVT-…`) with one *out* and one *in*
movement. Nothing new is stored on a sale: its service follows from the kind of order and the product.

Tests: `ServiceStockPersistenceTests`, `ServiceMenuTests`, `PortalManagementPagesTests.Services`, `DeviceToCloudTests`. The app's screens were drawn with the real code
and made-up data, not used on a real device yet.
