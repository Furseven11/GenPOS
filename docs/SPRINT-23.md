# Sprint 23: the owner portal as the main place to manage

Asked for by the owner on Dec 28, 2026: manage all stores and their devices on the portal, and do there what the app can do, in sync both ways. Adding and
editing on a device stays possible. Server only: migration `S23_PortalStock`, no new package, **no app update**. Tills need app 0.34.0 or newer for stock
(docs/SPRINT-20.md); products and prices also reach older apps. Change class: **minor** (no receipt, total or tax changes).

## 1. What the owner can do

| Page | What |
|---|---|
| *Products › Add product* | Name, SKU (next one suggested), category or a new one, tax, unit, price for all stores and per store, barcode, packs with their own price and barcode, opening stock per store |
| *Products › one product* | Now also SKU, tax, "cashiers may change its price", packs and barcodes |
| *Stock* | On hand, average cost and low level per store, search, low only |
| *Stock › one item* | Latest changes and who made them; correct stock (counted, add, take out with a reason); low-stock level |
| *Receive delivery* | Several items at once, by name, SKU or scanned barcode, in any unit of the item |
| *Changes made here* | Every portal stock change with its number (`WEB-000001` per store), and *Cancel*, which adds the opposite change |
| *Customers*, *Suppliers* | Find, add and edit them, hide them, block a customer's credit; what is owed at each store is shown |
| *My branches* | Each branch with its counters and links to its stock, deliveries and sales; *Add a branch* (name, short code, address), rename |
| *One counter* | Its state, and *Replace this device* (a code for the new device, then block the old one) |

Selling, the cash drawer, shifts and Z-readings stay on the till. Stock and prices are chosen **by store**, not by device: all tills of a store share them.

**Words** (owner, Dec 28, 2026), on every portal page and in the app: a **branch** is a place of the business; a **counter** is one POS linked to a branch;
a **device** is only the machine itself (installing, replacing); **Store** is only the sari-sari and grocery side of a business. Addresses, field names and
message kinds keep their old names (`/stores`, `store=`, `branch_id`).

**Finding things** (owner, Dec 28, 2026: "add filter, or category for users to easily navigate"): *Products* and *Stock* can be narrowed to a service (Store,
Carinderia, Fast food & café, Computers & gadgets) and a category; only the categories that service uses are offered. *Receive delivery* shortens its list of
suggestions the same way; a scanned barcode always works. The side menu follows the app's approved one: Home, *Manage* with Products, Stock and Reports under each
service, *Whole business*, *Branches*. The bottom of the menu shows the version (`TM_VERSION`, set by install.sh). `PortalItemFilters` holds the rule, which is the app's (`AreaFilter`).

## 2. Rules

- **One way in for stock.** Portal changes go through `reporting.file_stock_movement`, like the tills' ones: same lock, same numbers, same cost rule. They
  have no device; the document (`reporting.portal_stock_documents`) keeps who and when. Nothing is changed or deleted afterwards.
- Taking out more than there is, is refused. A **count** moves the stock by the difference with the number the page showed, so sales made meanwhile are not
  undone. The page warns when a till of the store has not synced in the last minutes.
- The same form sent twice counts once. An opening stock is refused when the item already has stock changes in that store.
- A new product is made with the same domain class as on a device. An SKU or barcode that another product has is refused, because devices would refuse it.
- Items with serial numbers were received and corrected on a device only, until docs/SPRINT-38.md.
- A portal delivery changes stock only. **What is owed to a supplier is not recorded**; receive it on a device under Suppliers for that.
- Customers and suppliers follow the devices' rules (one name and phone, limits, terms). Added here they get codes of their own (`CW0001`, `SW0001`), so an
  offline till's next `C0001` or `S0001` never meets them. Charges, payments and a supplier's TIN stay on the device. The audit log keeps codes, no names.
- A branch added here counts for the plan's number of branches, as one added in the app. Its code never changes. People get access to it under *Staff*; the
  first counter joins with a code from *Counters*. Adding a branch is on every plan.
- Only on plans with central management, as with products and staff before. Every change is in the portal's audit log.
- `tm_portal` may add movements and documents, never change them (deployment/cloud/db-roles.sql).

## 3. How it reaches the tills at once

The portal and the API are two programs. A saved change sends a PostgreSQL notification with the account's and store's id (no data); the API listens
(`PortalChangeListener`) and wakes the waiting tills. If a message is lost, the tills' sync every 2 minutes brings it.

## 4. Test on the live portal

The owner decided on Dec 28, 2026 that portal work skips Beta while only testers use the live system. Use a test item.

| # | Do | Expected |
|---|---|---|
| 1 | *Products › Add product*: name, price, a box of 12, opening stock 10 at your store | "Product added"; within moments it is on both tills with 10 in stock |
| 2 | Sell 1 on a till, open *Stock* | 9 on hand |
| 3 | *Receive delivery*: 1 box of the item | 21 on hand on the portal and on both tills |
| 4 | Open the item, *Correct stock*, counted, 20 | 20 everywhere, "Count -1" in Latest changes |
| 5 | Open the delivery under *Changes made here* and cancel it | 8 everywhere |
| 6 | Change the price on the portal, then on a till | Each side shows the other's change |
| 7 | *Customers › Add customer* with a credit limit, then change its phone on a till | It is on both tills; the portal shows the new phone |
| 8 | *My branches* | Your store with both tills |

## 5. Later

Quantity prices: done, docs/SPRINT-36.md. Stock transfers: done, docs/SPRINT-37.md. Items with serial numbers: done, docs/SPRINT-38.md. Still open: settings per device (printer, scanner), which need an app update.

## 6. Tests in the repository

`DeviceToCloudTests.Portal` (portal handlers with the portal's own login, real API, real devices), `PortalManagementPagesTests` (the real pages),
`AccountSeparationTests` (the new table).
