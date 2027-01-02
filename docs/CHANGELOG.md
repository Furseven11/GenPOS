# Changelog

Every entry is marked **minor** or **major**. A **major** change to an accredited version needs BIR
re-accreditation (docs/COMPLIANCE-PH.md). Nothing is accredited yet.

## App 0.54.0, server and owner portal: Delivery report (unreleased) — minor

- *Delivery report*: goods received from suppliers for any dates, with the total cost, what is paid and what is still to pay, and each delivery's items (docs/SPRINT-54.md).
- Owner portal: in every service after *Receive delivery* and under *Whole business*, for one branch or all, with an Excel file and printing. *Record a payment* opens the supplier.
- App: a card on top of *Reports*, with the deliveries of every counter of the branch and of the portal, CSV export and printing. Costs show only to people who may see them.
- Older deliveries are found too: the server reads them from what the counters sent before.
- Migration `S54_Deliveries` on the device and on the server, only adds. No new package. **Run `deployment/cloud/db-roles.sql` again in the server update, and update the server before the app.**
- Nothing changes in totals, tax, receipts, series or readings.

## App 0.53.0, server and owner portal: one pack in several sizes (unreleased) — minor

- A product can have the same pack more than once: "SACK 25 KG" and "SACK 50 KG", each with its own price and barcode, both counted in kilos (docs/SPRINT-53.md).
- A size smaller than the unit works too: add KG again with 0.5, and it is sold as "PACK 0.5 KG" at its own price.
- The size is in the name on Sell, receipts, receiving, stock, purchase orders, the product list file and the portal.
- What a size holds can't be changed, because its name says it: remove it and add the right one.
- No migration, no new package. **Run `deployment/cloud/db-roles.sql` again in the server update**: the portal may now add units. Update the server before the app.

## App 0.53.0, server and owner portal: Inventory value report (unreleased) — minor

- *Inventory value*: for each item the beginning stock, what was added, sold, and went out or came back, the ending stock, what a count found, and what the stock is
  worth at average cost (docs/SPRINT-52.md). For a service or the whole business, for any dates.
- Owner portal: in every service and under *Whole business*, for one branch or all, with an Excel file. App: a card on top of *Reports*, with CSV export and printing.
- Cost and value show only to people who may see costs.
- A count that is uploaded now names the items that were counted, so that the portal knows the ones that were right. No migration, no new package. Server and app in either order.

## App 0.52.0, server and owner portal: expiration dates (unreleased) — minor

- *Receive delivery*, opening stock and *Add stock* take an optional expiration date for each line, in the app and on the portal (docs/SPRINT-51.md).
- *Stock › Expiring soon* lists what has expired or expires within 30 days (the owner can change the number of days), with *Take out of stock*. Home warns too.
- Goods that are already in stock get a date on the item's own page.
- *Sell* stops when an expired pack of an item may still be on the shelf, and asks the cashier to look at the date on the pack.
- The dates are shared by the counters of a branch and the portal. Migration `S51_ExpiryDates` on the device and on the server, only adds. No new package. Update the server before the app.
- Nothing changes in totals, tax, receipts, series or readings.

## App 0.51.0, server and owner portal: bundle prices (unreleased) — minor

- A promo like "25 KG for ₱1,020": exactly that quantity at that total, and anything extra at the normal price (docs/SPRINT-50.md). 26 KG = ₱1,064.
- *Products › Wholesale and bundle prices* in the app and *Quantity prices* on the portal let the owner choose "or more" or a bundle for each unit. "Or more" works as before.
- Sell shows how the total was made. The sale and the receipt have a line for the bundle and a line for the rest.
- Migration `S50_Bundles` on the device only, adds two columns. No new package. Update the server before the app.

## App 0.50.0: the ten BIR gaps (unreleased) — **major**

- The Z-reading closes the business day: no sale, void, return, payment or new shift on that counter until the next day. Each missed day gets its own Z (docs/SPRINT-49.md).
- Registered receipts: "Less: Withholding Tax", a layout for non-VAT sellers, and "not valid for claim of input tax" on slips and non-VAT documents.
- X/Z-readings: discounts per type, VAT adjustments, net after voids and returns. Old readings keep their layout.
- BIR reports: the columns of Annexes E-1 to E-5, a header with seller, machine and user, and a report of handwritten replacements.
- *Sale details › Handwritten copy* records the booklet number that replaced a printed receipt (RR 16-2018).
- Activity log: user names and values, export and print.
- BIR details: dates and 14-digit TINs are needed. A counter that printed registered receipts is cleared only with the BIR's cancellation reference, and then can't sell until it is registered again.
- Migration `S49_BirGaps` on the device only, adds and changes nothing that exists. No server change is needed, no new package.

## Owner portal and app: the unit beside each quantity (unreleased) — minor

- *Add product*: the opening stock shows the chosen unit beside the box ("498 KG"), its cost says "per KG", and both follow when another unit is chosen. So does how many
  a pack holds, there, in the product's packs and in *New product* of a delivery.
- *Add product* and a product's page: a pack line with only a unit chosen is skipped. Before, a second line left on "Sack" stopped the whole form with "The product already has
  this unit." A pack or quantity price that is really wrong is marked in red, with the message beside it, and the form opens there. The message names the unit.
- What was typed for a new pack on a product's page stays after an error.
- App, with the next version: the low-stock warning, the cost when stock is added or received, and "holds how many" of a pack size name the unit.
- Server and app, in either order. No migration, no new package. Nothing is saved or counted differently.

## Owner portal and app: only the services a business has, and the cost of each product (unreleased) — minor

- *Reports › By business* and the quick search (Ctrl K) leave out services that the business doesn't have. In *Reports* one it used before stays while it has records that
  are not voided, so they can still be read.
- *Branches and modules* lists only what the business has, with one line on how to add another service. Before, the others were there in grey with "Not bought".
- *Products* has *Average cost* beside the price, for the same unit: what was paid, averaged over what the branches have in stock, as on the *Stock* page. In a service it is
  that service's own cost. A dash means that no cost is known, such as an item that was never received with a cost, or a dish. On a phone it is under the price.
- App, with the next version: *What does this branch sell?* lists only what the plan has, with the same line. One that the owner switched off on the portal stays in sight
  and says so.
- Server and app, in either order. No migration, no new package, no database right. No change to receipts, totals or tax.

## App 0.49.0, server and owner portal: QR advance orders for the Store (unreleased) — minor

- Customers scan a branch's QR code, order on their phone from anywhere, and pick up and pay at the branch (docs/SPRINT-48.md). On their own address, with a CAPTCHA.
- Counter: *Store › QR orders*, a strip and a bag with a number on *Sell*, *Accept and hold*, "not available" per item, and payment as a normal sale.
- Accepted orders hold their pieces; all counters of the branch see it.
- Owner portal: *Store › QR orders* with the settings per branch and A4 posters, each with its own link that can be switched off.
- The API and the portal answer only to their own host names; the portal's cookies start with `__Host-`. Everyone signs in to the portal once more.
- Migrations `S48_StoreOrders` on the device and on the server; `db-roles.sql` has to run again, which `install.sh` does. New `.env` values `ORDER_HOST` and `PUBLIC_HOST`.
- No new package. No change to receipts, totals or tax. Update the server before the app.

## App 0.48.0: the owner's list from testing 0.47.0 (unreleased) — minor

- Phones: every row of buttons has even widths and one line of text, and buttons are a little lower (docs/SPRINT-47.md).
- Stock on phones and the Z108 has one filter button, with low/out of stock and categories as checkboxes, more than one at a time.
- Payment: quick amounts and *Complete sale* on one line; the two Split buttons are together.
- Google Password Manager no longer opens over the app's forms. It doesn't fill in the sign-in page either.
- Fixed: text beside a switch or checkbox ran off a phone's screen. Fixed: *Sale details* and *Self-ordering* asked for a style or converter they did not have.
- No migration, no new package. No change to receipts, totals or tax.

## Server: harden the device and ordering limits before QR ordering goes public (unreleased) — minor

- The Cloud API's rate limits (device enrol, token, open, menu) now count a whole IPv6 /64 as one visitor, the way the owner
  portal already does. Before, one home or phone line could change its IPv6 address each request and slip past every limit.
- Issuing a device sign-in challenge now clears that device's own spent and expired challenge rows, so the `identity.device_nonces`
  table can't grow without bound from repeated anonymous requests.
- `deployment/cloud/db-roles.sql` has to run again on the server, which `install.sh` does by itself: `tm_api` is granted DELETE on `identity.device_nonces`.
- No client change, no database migration, no change to receipts, totals or tax. Server-only; found in the Jan 2 2027 security scan.

## App 0.47.0 and owner portal: search box for category and brand (unreleased) — minor

- Choosing a category or a brand has a search box, and a category with sub-categories opens and closes (docs/SPRINT-46.md). The same in the app and on the portal.
- On the portal a sub-category shows with the category above it, "Animal feeds › Hog feeds".
- On Android the keyboard closes when a list opens.
- *App settings* starts with one short line, without its own *Sign out*: that is in the menu of the profile circle, on every screen and device.
- Fixed: the Windows app stood plain white while it started, and could after sign-in while Home was reading its numbers. The loading screen is now there from
  the window's first moment, and Home shows at once.
- The loading screen has a bar and says what the app is doing. It also shows during Transfer, Reset and Restore.
- No migration, no new package. No change to receipts, totals or tax. The app and the server can be updated in any order.

## App 0.46.0 and server: transfer or reset a device (unreleased) — minor

- *App settings > Transfer or reset this device*, for the owner only (docs/SPRINT-45.md). Transfer takes the device to another branch or to another
  account, also a device that was set up offline. Reset makes it leave its business and start as new.
- Old sales and stock stay with the old place; the old database is kept on the device. A fresh backup file is asked for first.
- A device registered with the BIR can't be reset or go to another account, so its numbers and totals never start again.
- The owner portal shows *Moved* or *Reset* for a device that left. The old account isn't told which account it went to.
- Moving to another branch was under *Cloud account* before. No migration, no new package. Install the server first.

## App 0.45.0 and server: what a new branch sells (unreleased) — minor

- *Add a branch* on the owner portal asks what it sells: store, carinderia, fast food and café, computers and gadgets, one or more (docs/SPRINT-43.md).
- A new counter in that branch starts with those services. Before, it started as a store only.
- No migration, no new package, no new database right. No change to receipts, totals or tax.

## App 0.45.0 and server: product pictures from the owner portal (unreleased) — minor

- A product's page on the owner portal has a *Picture*: choose one and every counter gets it (docs/SPRINT-42.md). The portal shows how many counters have it.
- The server only hands pictures on. They wait in a folder outside the database (volume `tm-pictures`), in no backup, and are taken away once the counters
  have them. A counter that is added or comes back later, and the portal itself, get a picture from a counter that has it.
- A photo taken on a counter still stays on that counter.
- Migration `S42_ProductPictures` on the server (one small table: who has which picture). No migration on the counters, no new package, no new database right.
  No change to receipts, totals or tax. Install the server first; older apps go on working without the pictures.
- Product form in the app: an empty category or brand says *Select category* or *Select brand* instead of "(none)" and may stay empty. Every choice in
  *Details* has its name above it. On a phone the barcode and the texts beside the switches are no longer cut off.
- Serial numbers, specs and warranty show only for Computers & gadgets items, in the app and on the owner portal (also in a delivery's *New product*).
  On the portal they appear once that service is ticked. An item that already has a serial kind, specs or a warranty keeps showing them.
- *Add product* on the owner portal is a pop-up with two short steps: about the product, and which branches (docs/SPRINT-44.md). Every service has its own
  one, with only its own boxes; the rest is under *More details*. With one branch the second step is left out.
- Every form of a service offers only what belongs to it, on the portal and in the app: its own categories, brands and items in Add product, deliveries, stock,
  transfers, counts, orders, categories and recipes. A scanned item of another service is not taken; it says in which service it is. To use an item in one more
  service, tick that service on the product (*Used in*), or in the app choose *Use an item from another service*.
- A new category or brand has a **+** beside the list, which asks its name in a small pop-up over the form. The extra "Or a new ..." boxes are gone.
- On the portal the name on the receipt fills itself from the name while it is typed, as in the app, until it gets its own words.
- A product can be sold in all branches or only in chosen ones; change it later on the product's page. A counter of another branch doesn't show or sell it.
- Migration `S44_SoldAt` on the counters (one column; the products are downloaded once more). None on the server. Install the server first. A counter with an
  older app goes on showing every product until it is updated.
- A counter that loses power or is closed in the middle of an update of its database finishes the update at the next start. Before, it could stay on the
  loading screen. App only: no migration, no change to the records.

## App 0.44.0: grid or list on Sell (unreleased) — minor

- Phones, the Z108 and narrow windows: *More* is an icon with three dots, and offers Grid 2 × 2, Grid 2 × 3 or List (docs/SPRINT-41.md).
- The stock label no longer covers the initials of a product without a photo.
- No migration, no server update, no new package. No change to receipts, totals or tax.

## App 0.43.0 and server: settings of each counter on the owner portal (unreleased) — minor

- New *Counter settings* under Branches: printer, sign-in and lock, shift and cash drawer, discount limit and last receipt line of every counter
  (docs/SPRINT-40.md). Carinderia, Fast food & café and Computers & gadgets have their own *Settings* in their menu.
- Works both ways: a change on the counter shows on the portal, a change on the portal reaches the counter within moments, or when it is online again.
- App: the automatic lock follows a changed time at once, without signing in again.
- No migration, no new package, no new database right. No change to receipt numbers, totals or tax.

## App 0.42.0 and server: own modules, stock and prices for every service (unreleased) — minor

- Every service has its own Products, Categories, Receive, Stock, Sales and Reports, on the owner portal and in the app (docs/SPRINT-39.md).
- Stock is kept per service. *Move to another service* takes goods from one to the other. A sale takes from the service that sells.
- A product can be used in several services ("Also used in"), each with its own price. The first price counts until a service sets its own.
- The app's *Sales* under Whole business is now *All sales*, with a total per service.
- Phones: all tools of a service are in view (two rows, nothing to slide), cards reach both edges, no cut-off names, stock actions are small tiles, and the last
  place of the bottom bar is called *Business*. The portal's lists start higher on a phone.
- Migration `S39_ServiceStock` in both databases and new database rights (`db-roles.sql`). No new package. No change to receipts, totals or tax. Install the
  server first, then every counter of a branch on the same day.

## Server and app 0.41.0: items with serial numbers on the owner portal (unreleased) — minor

- Products, deliveries, stock corrections and transfers on the owner portal take serial numbers and IMEIs, and a new *Serial numbers* page lists every unit with
  its history (docs/SPRINT-38.md). Specs and warranty of a product can be set there too.
- App fix: when a transfer was received twice and one receipt is taken back, units that the other receipt holds stay in stock.
- New database rights for the portal (`db-roles.sql`). No migration, no new package. No change to receipts, totals or tax.

## Server: stock transfers on the owner portal (unreleased) — minor

- New *Transfers* page: send stock from one branch to another, receive it, settle what is missing, and cancel (docs/SPRINT-37.md). Works together with the
  transfers on the counters. A transfer sent from a counter is still cancelled on that counter.
- New database right for the portal (`db-roles.sql`). No migration, no new package, no app update. No change to receipts, totals or tax.

## App 0.41.0 and server: quantity prices on the owner portal (unreleased) — minor

- *Products* and *Add product* on the owner portal have a table of quantity prices per unit, for all branches (docs/SPRINT-36.md). The counters charge them by
  themselves; a change made on a counter shows on the portal. The product list shows them under the normal price.
- App: a quantity price or the *Wholesale* button never costs more than the branch's own normal price; the counter charges the lower one. Earlier sales stay as
  they are.
- No migration, no new package. No change to receipts, how totals are added up, or tax.

## App 0.40.0 and server: logs of each device on the owner portal (unreleased) — minor

- New *Logs* page under Branches: what happened on every counter in plain words, newest first, by period or any one day, branch, counter, kind and person
  (docs/SPRINT-35.md). *To check* shows only voids, refunds, failed sign-ins, short drawers, app errors and the like.
- The app sends a cut-down copy of its audit trail after each complete sync, up to 90 days back the first time. Sales already show for every app version.
- The device now also records *back online* and *app updated*. The audit trail itself, its hashes and what may be changed on a device stay as they were.
- Migration `S35_DeviceLog` on the server only, and new database rights (`db-roles.sql`). No new package. No change to receipts, totals or tax. Install
  the server first, then the app.

## App 0.39.0: full screen on Sell (unreleased) — minor

- Phones, the Z108 and narrow windows: the products fill the Sell screen (docs/SPRINT-34.md). Categories on top, then the scan box, then 2 × 2 or 2 × 3
  product cards, and one green cart bar with the number of items and the running total. A tap on it opens the sale, with Pay.
- The bar with Home, Sell, Manage and Whole business makes room on the tills; the arrow in the top bar goes back, and asks first about a sale not paid.
  The Back key of Android now does the same instead of leaving at once.
- *Sale complete* is a small message that closes by itself after 1.5 seconds, instead of a screen. The receipt still prints by itself; *Print receipt* on the
  message prints a second copy, marked REPRINT.
  The check mark on it moves (the owner's own animation).
- Payment: one row of smaller, equal buttons, with bank transfer and installment inside *Other*. A *Wholesale* button in the open sale.
- PC screens keep the products and the sale side by side. No migration, no server update, no new package. No change to the content of receipts, totals or tax.

## Server: short edits in pop-up forms on the owner portal (unreleased) — minor

- Category, brand, customer, supplier, branch, stock correction and low-stock warning open in a pop-up over the list, with a double click or double tap
  (docs/SPRINT-33.md). The list stays in place and shows what was saved in green. Leaving with something typed asks first.
- *Add category* takes its sub-categories and its products in the same form, saved with one button. Only products without a category are offered.
- The list of categories shows sub-categories under their category, and how many products have none.
- No migration, no new package, no app update. No change to receipts, totals or tax.

## Server: receive many items fast on the owner portal (unreleased) — minor

- *Receive delivery*: scan barcodes one after another, with a scanner or the camera; quantity and cost can wait (docs/SPRINT-32.md).
- Unfinished deliveries are kept while typing and can be finished later on any device. Nothing is in the stock before *Receive into stock*.
- A scanned barcode that is no product yet asks at once: *Add now* or *Skip*. The barcode icon in the scan box opens the camera, as on Sell.
- *New product* in a pop-up, without leaving the delivery. An item can be taken off the list, and can have a remark.
- Migration `S32_DeliveryDrafts` on the server only. Adds ZXing (free) as a script file for browsers without their own barcode reader. No app update. No
  change to receipts, totals or tax.

## App 0.38.0 and server: e-wallet setup on the owner portal (unreleased) — minor

- New *Wallets & fees* page: wallets, services, billers, service fees and load commissions are set once and reach every counter (docs/SPRINT-31.md).
  Cash-in, cash-out, load and bills payments are still recorded on the counter.
- Nothing changes on any counter until the owner saves the page the first time. After that a change on a counter reaches the portal and the others too.
- Device migration `S31_ServiceSetup` changes no table (it reads the shared records again once). No server migration, no new package. No change to
  receipts, totals or tax. Install the server first, then the app.

## App 0.37.0 and server: move a device to another branch (unreleased) — minor

- The owner makes a code on the portal (Counters, the device, *Move to another branch*) and types it on the device (Settings, Cloud account). The device
  uploads everything, leaves its branch and joins the other as a **new counter** with its own series, Z-counter and grand total (docs/SPRINT-30.md).
- Old sales and stock stay with the old branch, and the old database is kept on the device. The old counter shows as *Moved* on the portal.
- Product pictures stay on devices. They are never uploaded, stored on the server, or carried along in a move.
- No migration, no new package. No change to receipts, totals or tax. Install the server first: an app 0.37.0 can't move against an older server.

## Server: unpaid deliveries on the owner portal (unreleased) — minor

- *Receive delivery* can be paid in full, not paid yet or partly paid, with a due date; what is owed is recorded at that branch (docs/SPRINT-29.md).
- A supplier's page shows what each branch owes and its deliveries and payments, and records a payment or takes one back.
- Migration `S29_PortalPayables` on the server only. No new package, no app update. No change to receipts, totals or tax.

## Server and app: brands, categories and deleting on the owner portal (unreleased) — minor

- New *Categories* and *Brands* pages, and a brand when adding or editing a product (docs/SPRINT-28.md).
- Products, categories, brands, customers and suppliers can be deleted. Never used: deleted completely. With sales, stock or a balance: removed from
  selling and from every list, old records stay. The portal says which before the owner confirms.
- A sale made offline before the counter heard of the deletion is kept.
- Migration `S28_DeletedRecords` on the server only. No new package. No change to receipts, totals or tax. Devices take erased records off with the next
  app update; until then they hide them.

## Server: no wasted space on the owner portal (unreleased) — minor

- A slim top bar with the search, the date and time, and the owner's name, which opens Profile and Sign out. The name shows once. Pages are wider, and Home
  has no empty box on a day without sales (docs/SPRINT-27.md).
- New *Profile* page: change your name, and your password (needs the present one).
- Lists and the side menu no longer show a scrollbar when everything fits.
- Every counter shows *Online* (green dot) or *Offline* (grey dot, with its last sync) instead of "Uploading" next to "20 hours ago".
- No migration, no new package, no app update. No change to receipts, totals or tax.

## Server: new sign-in page and "Remember this device" on the owner portal (unreleased) — minor

- The sign-in page has the same look as the app: a blue card with the owner's logo moving, the portal's own screens faded behind it (sample figures),
  four strengths of the POS, and a link to the Fourseventechnology.com portfolio (docs/SPRINT-26.md).
- The boxes have icons, and every password box on the portal can show what is typed.
- *Remember this device for 15 days* at the authenticator code: after that, only the email and password in that browser. *Remembered devices* in the
  account menu lists them, forgets one, or signs out everywhere else. A new password or a reset ends all of them.
- Email addresses on the portal's pages no longer open Cloudflare's "Email Protection" page: every page now tells Cloudflare not to change it
  (`Cache-Control: no-transform`). Cloudflare then sends the pages uncompressed; styles, scripts and pictures are still compressed.
- No migration, no new package, no app update. No change to receipts, totals or tax. The provider portal still asks for its code every time.

## Server: profit of all counters on the owner portal (unreleased) — minor

- New *Profit* page (docs/SPRINT-24.md): income, costs, gross profit, expenses and profit after expenses for today, yesterday, this week, this month or last
  month. Below it the same by business (Store, Carinderia, Fast food & café, Computers & gadgets, E-wallet & bills), by branch, by counter and day by day.
- Sales that were recorded without a cost are pointed out, with the items, the reason and an estimate. Recorded sales are not changed.
- No migration, no new package, no app update. No change to receipts, totals or tax.

## 0.36.1: the new sign-in and lock screens on every device (unreleased) — minor

- The PC, tablets and the Z108 get the sign-in and lock screens that phones have: curved light top, blue card, round logo, rounded boxes.
  On a wide window the logo is beside the form, so the digits and the button fit a low screen. Low upright screens leave the logo out.
- On a PC the PIN box is ready for typing after a name is picked and on the lock screen, and a keyboard can pick a name.
- Same sign-in work and rules as before (names or username, PIN or password, lockout, auto sign-in, fingerprint). No migration, no server update.

## 0.36.0: new menu (unreleased) — minor

- The menu is *Home, Sell, Manage, Whole business*. Under Manage every service has the same tools in the same order: Products, Stock, Orders, Reports,
  Settings (docs/SPRINT-25.md). A sidebar on a PC, a bar at the bottom on phones and the Z108.
- The product page starts with *Change price* and *Add stock*. Stock shows out and low items first, with *Add* beside each.
- Category buttons on every list of items, with only the categories that the service uses.
- *Branch* is a place, *Counter* is one POS, *Store* is only the grocery service. Codes and records keep their names.
- Phones that darken apps by themselves no longer do it to this one, so typed text stays readable.
- No migration, no server update, no new package. No change to receipts, totals or tax.

## Server: manage products and stock on the owner portal (unreleased) — minor

- The portal adds products with packs, barcodes, prices per store and opening stock, and changes SKU, tax, packs and barcodes (docs/SPRINT-23.md).
- New *Stock* and *Receive delivery* pages, by store: receive deliveries, correct or count stock, set low-stock levels, cancel a portal entry.
  Each entry has a number (`WEB-000001`) and stays on record.
- New *Customers* and *Suppliers* pages: add, edit, hide, credit limit and terms, with the balance at each store.
- New *My branches* page with each branch's counters, *Add a branch* and renaming, and a page per counter with *Replace this device*.
- *Products*, *Stock* and *Receive delivery* can be narrowed to a service and a category. The side menu has Home, *Manage* (Products, Stock and Reports under each
  service), *Whole business* and *Branches*, as the app's new menu.
- The bottom of the menu shows which version of the portal runs, with the same code as the "Version:" line of the install.
- The portals say **Branch** for a place and **Counter** for a POS linked to it, everywhere. The monthly CSV's *Store* column is now *Branch*.
- Online tills get a portal change within moments instead of on their next sync.
- Items with serial numbers are still received on a device.
- Migration `S23_PortalStock` on the server only. No new package, no app update. No change to receipts, totals or tax.

## 0.35.0 and server: last-piece check (unreleased) — minor

- New setting for each store, **off until turned on**: *Settings › Last-piece check* (docs/SPRINT-21.md). When a sale would leave an item almost out,
  the till that punches it first gets the last pieces and the other till sees "The last piece is being sold on ...".
- Removing the item, clearing the cart or paying lets go of it at once. A forgotten cart lets go after 5 minutes.
- Selling a piece that the store's stock does not have, or that another till holds, asks "Sell anyway" and needs a new right (managers have it;
  a cashier asks for a manager's PIN). The audit log keeps which items.
- A till without internet warns and sells, or asks for a manager if the store chooses that. Normal items are sold without a check.
- Needs the server update first, then app 0.35.0 on every till of the store. Older apps go on as before, without the check.
- Migration `S21_LastPiece` on the server only. No new package. No change to receipts, totals or tax.

## Server: "Forgot your password?" on the owner portal (unreleased) — minor

- The sign-in page has *Forgot your password?* (docs/SPRINT-22.md). The owner types their email and gets a link to choose a new password. It works once,
  for 60 minutes. The authenticator code is still asked, so a lost phone is still sorted out with `portal-user reset` or from the provider portal.
- The page says the same for every address, so nobody can find out who has an account. 3 emails an hour and 6 a day per address.
- After a change the owner gets an email about it, the lock after 5 wrong tries is lifted, and other open sessions end within 30 minutes.
- The sign-in page no longer shows a server command. Without a mailbox on the server the page says to write to possupport@.
- No migration, no new package, no app update.

## 0.34.0 and server: one stock for all tills of a store (unreleased) — minor

- Tills of the same store share their stock (docs/SPRINT-20.md): a delivery, sale, void, return, adjustment, count or transfer on one till changes the
  stock on the others, normally within seconds while they are online. Offline tills go on selling and catch up by themselves.
- Tills that counted separately until now come together by themselves: each gets the other's changes. **Do not correct the numbers by hand before the update.**
- Quantity prices and low-stock levels are shared too. Ones made earlier are sent to the other tills after the server update.
- *Stock* and *Sync* show when the stock was last updated. The history of an item says "other till" where it applies. Starting a stock count warns
  when another till is not online or has an older app.
- Sales are always saved before downloads. Saving a delivery, a transfer or a low-stock level no longer fails when a download changes the same item.
- Needs the server update and app 0.34.0 **on every till of the store**. An older till still uploads its changes but does not receive the others'.
- Not shared yet: utang and supplier balances. Two offline tills can still both sell the last piece; the stock then shows below zero.
- Release script: the Android build checks the keystore password at the start and asks again when it is mistyped.
- Migrations `S20_SharedStock` in both databases. No new package. No change to receipts, totals or tax.

## 0.33.5 and server: the portal shows the last sync (unreleased) — minor

- Owner portal, *Devices* and *Dashboard*: **Last sync** is the last time the device finished syncing, also when it had nothing new to send.
  **Last new record** is the old "Last upload". Before, a till without new sales looked as if it had stopped syncing. Works with apps already installed.
- The app says its version with every sync, so the portal shows an update within minutes and not only after the next sale (needs app 0.33.5).
- The provider portal still shows the last new record. No migration, no new package. No change to receipts, totals or tax.

## 0.33.4: Sell screen on phones (unreleased) — minor

- Phones: the Sell and Carinderia tills use the layout made for the Z108. Products are on top, one per row, with the whole name, price and stock;
  the sale is below, with the total and *Pay* always in view. *Full list* gives the sale the whole screen and *More* shows the other buttons.
- All devices: the sale on the screen shows the full product name. Receipts and saved sales keep the receipt name (at most 32 characters).
- No database change, no new package. No change to receipts, totals or tax. The Z108 and Windows layouts are unchanged.

## 0.33.3: Sell screen on the Z108 (unreleased) — minor

- Z108 and other upright Android terminals: the Sell and Carinderia tills have their own layout. Products are on top as low, wide cards with
  photo, name, price and stock; the sale is below, with the total and *Pay* on one line that never scrolls away. Before, the discount and
  customer boxes left the list of sold items no height at all at some display sizes.
- *Full list* gives the sale the whole screen (the scan box stays). *More* shows Drawer, Held carts, Sales, E-wallet & bills and Wholesale all.
  Discount, customer and SC/PWD come after the last item of the sale. Payment uses the whole screen.
- Ordinary phones and Windows are unchanged. No database change, no new package. No change to receipts, totals or tax.

## 0.33.2: USB receipt printers on Windows (unreleased) — minor

- Windows: *Receipt printer* has a new choice, **Printer connected to this PC (USB)**, with a list of the printers installed in Windows. Receipts,
  slips, readings, labels, kitchen tickets and the cash drawer use the chosen one. Android is unchanged.
- If the printer is off, unplugged, paused or out of paper, the app says so, and that receipt does not come out later as a second copy.
- No database change, no new package. No change to receipts, totals or tax.

## Server: provider portal on the office network (unreleased) — minor

- The provider portal can also open without SSH, at `https://<server>:5443`, on the office network and its VPN. Encrypted, and only for the
  devices you allow (`sudo tm-admin-portal`). Off until switched on; password and authenticator code as before. No app change, no migration.

## 0.33.1: cart items visible on phones (unreleased) — minor

- Phones: the cart shows its items in full, also with the "No shift open" message. The message is one line (tap it to open a shift), the cart gets
  more of the screen while selling, and *Drawer* and *Wholesale all* moved to the sideways-scrolling row of buttons above the products.
- The cart scrolls to the item just added, on every device. Phone product tiles are shorter.
- The scan box hint is shorter, so it is no longer cut off on PCs. No database change, no new package. No change to receipts, totals or tax.

## 0.33.0: QR menu over the internet, step 3 (unreleased) — minor

- The QR menu can also **work over the internet** (switch under *Self-ordering*): customers use mobile data or any Wi-Fi, over HTTPS. The till needs
  internet and a linked cloud account. **Update the server first**; it only passes requests to the till and stores nothing. No migration.
- Orders from the internet show as *Phone, internet* and have their own, smaller limits.

## 0.32.0: QR menu on customers' phones, step 2 (unreleased) — minor

- Fast food & café: customers can scan a **QR code** and order on their own phone over the store's Wi-Fi, without internet. The order comes to the
  same **Waiting to pay** list and is paid at the counter. Off until switched on under *Set up fast food > Self-ordering*.
- The till prints the QR code on the receipt printer or saves an A4 poster, with a second code that joins the customers' Wi-Fi if wanted. It warns
  when its address changed since the last print. A new code stops all old ones.
- One unpaid order per phone, limits per address and for all phones. A phone's connection is not encrypted (docs/SPRINT-19.md §6).
- The kiosk and phones tell customers how long the order waits. No database change, no new package. No change to receipts, totals or tax.

## 0.31.0: self-ordering kiosk, step 1 (unreleased) — minor

- Fast food & café: a second device can be a **kiosk** where customers choose dine-in or take-out, sizes, meals and changes, and send the
  order. It gets a number (Q12) and shows at once on the cashier's new **Waiting to pay** list; the cashier opens it, changes or discounts it
  as any other order, and takes the payment. Works over the store's Wi-Fi without internet. Guide and test list: docs/SPRINT-19.md.
- A kiosk order is a request, not a sale: no receipt, no invoice number, no stock movement, in no total or report until it is paid. The till
  works out the price again and refuses an order whose total changed. Unpaid orders go away after 15 minutes, or the time the store sets.
- Off until someone with the food settings right turns it on (*Set up fast food > Self-ordering kiosk*). A kiosk is added with a one-time code
  and can be removed at any time. It is left only with its own exit PIN.
- Kiosk security: everything between kiosk and till is encrypted and can't be sent again; limits on orders per kiosk; the store's own time limit
  for unpaid orders; the cashier can pause kiosks and remove all unpaid orders; a device that tries to break in is blocked and reported; wrong
  exit PINs wait longer each time. What happens in each case: docs/SPRINT-19.md §6. A kiosk added with an earlier test build must be added again.
- New local table `self_orders` (migration `S19_SelfOrders`, SQLite only; the app backs up first as always). Nothing new is uploaded and the
  server is unchanged. No new package. Release Android builds now allow plain HTTP to the device itself (127.0.0.1) for the kiosk's page.
- The Beta sample store has a meal, sizes and changes in its café menu.
- To check with the tax practitioner before live use: RMO 24-2023 seems to ask for registration and a Permit to Use for ordering machines.
  No change to receipts, totals, numbering or tax.

## Beta: a second app and server to test updates first (unreleased) — minor

- `-p:Beta=true` builds **TindahanMate Beta** (`com.universalpos.app.beta`) from the same code. It installs beside the live app with its own
  icon, data, key, backups, server address and update list. Every Beta screen has an orange line and every Beta print says BETA TEST, NOT
  VALID. It can't be registered with BIR, so it is not a training mode in a business build (COMPLIANCE-PH.md). Guide: docs/BETA.md.
- Its first screen can fill it with a made-up store: 440 products with stock, 45 customers with utang, suppliers, staff, expenses and 30
  days of sales. New project `UniversalPOS.SampleStore`, referenced by the Beta build only; it has no new package.
- `tm-beta.sh` and `docker-compose.beta.yml` run a separate Beta copy of the server on the same machine. The live files are unchanged.
- `Publish-Release.ps1` has `-Beta`, and `-SendTo` copies a release to the store's own server. A live release reminds you when that
  version was not in Beta first.
- The live app: same version, id, data and screens. No migration, no change to records, totals, numbering or tax.

## 0.30.1: one continuous opening screen on Android (unreleased) — minor

- Opening the app no longer shows the logo, then plain blue, then the logo again. The splash screen now stays until the loading page's
  logo is ready in the same place and size; the logo then grows and the name appears. The status and navigation bars stay blue meanwhile.
- The database is opened in the background, so the loading screen keeps moving instead of freezing. What is opened, checked and backed up,
  and the messages when it fails, are the same.
- Phones: the screen title at the top is no longer cut off ("Settin..."). It has more room and long titles use two lines.
- Windows has no splash screen and still plays the full logo animation. No migration, no change to records, totals, numbering or tax.

## 0.30.0: the owner's icon set and a clean loading screen (unreleased) — minor

- The owner's 35 icons in the whole app (Android phones, tablets and Windows share the screens), the owner portal and the provider
  portal: blue blocks in the menus and cards, white and orange on the navy menu, navy and orange elsewhere. The files are used as they are.
- Plain signs the set has no drawing for (arrows, close, menu, calendar, clock, fingerprint, phone, bank, sign out, info) stay as they were.
- The loading screen shows only the owner's logo animation on blue. The version, maker, tagline and "Opening local database" are gone from
  it; the version stays on the sign-in and lock screens. If the data can't be opened, the message is shown in full, with the version.
- New free package `SkiaSharp.Extended.UI.Maui` (MIT) plays the animation, which makes the installers some megabytes larger. No migration,
  no change to records, totals, numbering or tax. The portals change with the next server install.

## 0.30.0: fingerprint instead of the PIN (unreleased) — minor

- On Android 10 and later with a fingerprint reader, one user per device can sign in and unlock the screen with a finger. They turn it on
  themselves with their PIN, in *PIN, password and fingerprint* (the menu under their initials). PIN and password keep working.
- It turns itself off when the PIN is changed or reset, or a finger is added to the phone. Locked and disabled users stay out, and a
  manager's approval still needs the PIN. Sign-in and unlock entries in the audit log say which way was used.
- New Android permission `USE_BIOMETRIC`. No new package, no migration, no change to records, totals, numbering or tax.

## Provider portal builds again in Visual Studio (unreleased) — minor

- Building the whole solution on Windows no longer fails from the second build on (MSB4018 in UniversalPOS.Provider). Build files only:
  no change to the POS app, the database or what the portal does.

## 0.29.1: the Sell screen on phones (unreleased) — minor

- The red "No shift open" message shows in full above the cart, and a tap on it opens the drawer screen.
- Buttons no longer lose their last word ("Held carts", "Sales", "E-wallet & bills"), here and on the fast food set-up screens.
- Phones give the items in the cart more room: the title and initials are left out, and the order buttons, discount and customer rows
  scroll with the items. Total and Pay stay in view. The PC and tablets keep their layout.
- A shorter hint in the scan box, and dark clock and battery icons at the top of the screen.
- No migration, no change to records, totals, numbering or tax.

## New sign-in screen on phones (unreleased) — minor

- Phones get their own sign-in screen from the owner's concept: light top with a curved edge, blue card, round logo, rounded boxes and a
  white Sign in button, in the TindahanMate colours. The PC and tablets keep the card they have.
- Same sign-in work and rules as before (names or username, PIN or password, lockout, auto sign-in). No migration.
- The lock screen on phones has the same look. On narrow phones the keypad of the approval screen no longer loses its outer edges and the
  app's name stays on one line on the start screens.

## New TindahanMate logo (unreleased) — minor

- The owner's final logo on the app icon, the splash screen (now blue), the menu, the start and sign-in screens, the Windows setup, both
  portals, their browser tab icon and home screen icons. The files are used as they are; printed receipts don't change.
- No migration, no change to records, totals, numbering or tax.

## 0.29.0: the 20 things that keep an app from breaking (unreleased) — minor

- **App**: errors inside the app reach the provider's *Problems* page as names of code only, never a message or a record. A Wi-Fi with a
  sign-in page gives a message that says so.
- **Uploads**: a record with a damaged character no longer stops every upload after it.
- **Portals**: changed or cut addresses no longer fail; a refused form says why; unknown addresses are *not found* for everybody; forms are sent
  once; a bar shows while a page is on its way; a page while the portal restarts; limits on reading and on the size of forms.
- **Provider portal**: *Extend* can't add the days twice.
- **Server**: `tm-logs.sh` searches 30 days of logs, `tm-watch.sh` emails when something stops or a backup fails. Three new log volumes.
- No migration, no change to records, totals, numbering or tax (docs/SPRINT-18.md).

## Provider portal: the 12 things of an admin page (unreleased) — minor

- **Client list** shows when each client joined and when they last signed in, can be sorted, and finds a client by mobile number too.
- **Quick actions** on a client's page: send a sign-in reset, see what they see (only when the owner allows it), suspend.
- **Problems**: set-aside uploads, quiet devices, failed pages and requests, links that can't be emailed and locked sign-ins, each with the
  client it happened to. Only the page and the kind of error, never a message or a value.
- **Features**: one switch that turns a feature off for every client until it is switched on again. Ways of selling can't be switched off
  for everyone. The owner portal says "Paused by your provider".
- Server only: migrations `S17_*`. No app update, no change to records, totals, numbering or tax.

## Provider portal (unreleased) — minor

- **A portal for the provider** over all clients: client numbers, search, trials and end dates, plans, modules, limits, devices, owners' sign-ins,
  notes and an activity log. Opened through SSH only, never from the internet.
- **Clients' records stay closed** to the provider. The owner can allow a look for 1 hour in *Support access* (owner portal), sees every page
  opened and can stop it.
- **New owners** choose their own password with a one-time link; a reset is emailed to the owner only.
- `tm-admin.sh account list` shows the client number and the client's own device limit.
- Server only: migrations `S16_*`, two new database logins, one new container. No app update, no change to records, totals, numbering or tax.

## Portal redesign (unreleased) — minor

- **New look for the owner portal**: grouped menu that can be narrowed, quick search (Ctrl K) for pages, reports, products and serial numbers,
  store and period pickers in one place, two-column edit pages, switches for modules, a new sign-in page, and phone layouts.
- **Dashboard**: net sales with the chart in one panel, compared with the period before until the same time; device health; latest sales. It
  refreshes by itself every 2 minutes while someone uses it.
- **Reports** are grouped as Money, Stock, Accounts and By business. **Sales** has a filter and a total.
- **A report page for each business**: Store, Carinderia, Fast food & café, and Computers & gadgets each show their own net sales, profit, what
  sold and stock, by the same rules as the app. Fast food orders no longer count under Carinderia.
- **Install the app** (menu *Stores*): the current Android and Windows installers with version, size and what's new, a QR code to download on the
  phone, and the install steps. It follows `manifest.json` in the updates folder, so a new release shows by itself; an installer that is missing
  or only partly copied is not offered.
- Server only: migration `S15_BusinessReports` (sale and return lines, order code), filled from what the devices already uploaded. No app
  update, no change to records, totals, numbering or tax.

## 0.28.0 — the owner sets up a new device (unreleased) — minor

- **A new device joined with a device code shows the owner's own name and username.** The owner only chooses a PIN and password for that device
  and is the Owner there too. Before, it asked for a new store admin with another username. PINs and passwords still never leave a device.
- Products and staff download before the first sign-in. The sign-in screen says when someone has no PIN on this device yet; the owner sets it in *Users*.
- Only an owner can reset an owner's PIN. Before, a store admin could.
- Fixed: a set-up screen left open for a while could end with "This device already has users" and no way to sign in, and a large product list
  could be downloaded incompletely. A device stuck there can be set up after this update.
- No server update, no migration. `com.universalpos.app` 0.28.0 (31).

## 0.27.0 — one place per business (unreleased) — minor

- **Each business has its own screen**: Store, Carinderia, Fast food & café and Computers & gadgets each hold their selling, products or menu and
  supplies, stock (receive, adjust, count), reports and settings.
- **Used in** on a product says which businesses use it. Lists, stock counts and reports opened from a business show only its items. Stock,
  prices, receipt numbers, cash and X/Z stay shared.
- The menu is shorter and grouped. A store with one business sees only that one. *Settings* now has set-up only, in groups.
- Home shows a card per business with its Sell button.
- The product file has an optional `used_in` column.
- Local migration `S15_ProductAreas`; the app backs up first. No server update. `com.universalpos.app` 0.27.0 (30).

## 0.26.1 — reconnect a device to the cloud (unreleased) — minor

- **Reconnect**: a device the cloud no longer accepts can be put back in *Settings › Cloud account* with a device code from the portal and the
  owner password, also when it is already read-only. Records, receipt numbers and waiting uploads stay. Not possible when another counter
  already continues its receipt numbers.
- Home and *Cloud account* say why the device is refused and the date and time it becomes read-only.
- A lost connection or a closed app during the sign-in renewal no longer locks a device out of the cloud (server).
- Windows: only one copy of the app can be open. Two copies shared one cloud sign-in and could lock the device out.
- Home: "Needs attention" is no longer cut off on the right; the menu highlight follows the screen that is open.
- Server and app both change; update the server first. No migration. `com.universalpos.app` 0.26.1 (29).

## 0.26.0 — computers and gadgets (unreleased) — minor (to confirm, docs/COMPLIANCE-PH.md)

- **New module Computers and gadgets**, off until switched on: serial numbers and IMEIs from delivery to sale, on transfers and returns, with a
  lookup of every unit. The receipt prints the serial and the warranty.
- **Warranty** per category or product; claims and paid repairs as job orders with a slip. A swapped unit keeps the first warranty dates and
  needs a manager.
- **Quotations and PC builds** with prices that hold until a date, sold at the till, and ready-made packages.
- **Reservations and pre-orders** with a deposit slip; the deposit is used at pick-up.
- **Installments**: lender, months and approval code on the payment, and what each lender still owes.
- **Sold by** per item, new reports, and *Reports › Computers & gadgets* on the portal with a serial search over all stores.
- With the module off nothing changes in sales, numbering, totals, tax or X/Z. Deposits go through the cash drawer and are not sales.
- New permissions for serials, quotations, reservations, jobs and installments. Local migration `S14_Gadgets`; the app backs up first.
  Update the server first (migration `S14_Gadgets`). `com.universalpos.app` 0.26.0 (28).

## 0.25.0 — stock transfers between stores (unreleased) — minor

- **Transfers between stores**: send goods to another store of the business, print a slip, count them in at the other store by scan or with
  *All arrived*, and settle what is missing (put back, or loss). Goods on the way are in neither store's stock. Hidden with one store.
- The slip has its own TRF number and says *STOCK TRANSFER BETWEEN BRANCHES, NOT A SALE*. Quantities only, no costs.
- A sent transfer can be cancelled until the other store receives it; once uploaded, the server decides. Two receipts of the same goods and
  a receipt after a cancellation are flagged, and a manager takes one receipt back.
- Home shows *On the way to you*. Starting a stock count warns when a transfer is not received yet.
- New permission `inventory.transfer` for owner, admin and manager; a cashier needs a manager's PIN.
- Portal: *Reports › Transfers* (value on the way, lost in transit) and dashboard alerts for late, missing and double-received transfers.
- **Fixed**: a second store added in the app was not known to the server for linking a device, so no device could join it, and the portal did
  not list it. It is now added within the plan's store limit, also for stores added before this update.
- No change to sales, numbering of sales documents, totals, tax or X/Z. Local migration `S13_StockTransfers`; the app backs up first.
  Update the server first (migration `S13_StockTransfers`). `com.universalpos.app` 0.25.0 (27).

## 0.24.0 — modules, and fast food & café (unreleased) — minor

- **Modules**: *What does this store sell?* (Settings) turns on Store, Carinderia, Fast food & café, and E-wallet. The rest stays out of
  the menu and nothing is deleted. The portal page *Stores and modules* decides per store, and `tm-admin.sh account add-module`,
  `remove-module` and `modules` decide per account. An update changes nothing by itself: Sell stays on, Fast food starts off.
- **Fast order**: the owner's menu board, pay first, order number such as A27 on the receipt and the kitchen ticket, which prints by
  itself. The order number is separate from the receipt series. No service charge and no container charge on fast orders.
- **Sizes and meals**: a price per size, *Make it a meal* with a larger version, changes and extras, all on one panel.
- **Ready list**: Preparing, Ready, Claimed, with late orders marked. Voiding a sale takes its order off the list.
- **Recipes**: a sale takes its ingredients from stock and the item's cost comes from them. A void puts them back, a return doesn't.
- New reports: late orders, best sellers by size, meals sold, ingredients used, food cost.
- Take-out SC/PWD on a fast order: a meal's side and drink count as items of the person's meal, an extra such as cheese doesn't.
- No change to numbering, totals, tax or X/Z of existing sales. Local migration `S12_FastFood`; the app backs up first as always.
  Update the server first (migration `S12_Modules`). `com.universalpos.app` 0.24.0 (26).

## Server — owner sign-up and account commands (unreleased) — minor

- Store owners can make their own free trial account on the portal, by email with a code or with Google, always with an authenticator app.
  Closed until the server owner opens it (`deployment/cloud/SIGN-UP.md`). Draft terms and privacy notice at `/terms` and `/privacy`.
- `tm-admin.sh account ...` and `plan ...`: list, extend, change plan, suspend, and change what a plan includes.
- Portal sign-in: a limit on tries per internet address, and one message for a wrong password, a locked account and an unknown address.
- No change to the POS app or printed documents.

## 0.23.0 — plans and the free trial (unreleased) — minor

- A linked device now knows its account's plan from the server and shows it under Settings › Cloud account. Existing businesses are
  on the Unlimited plan and notice nothing.
- Free trial plan: 1 store, 1 device, 30 days, without carinderia, e-wallet and bills, new utang, suppliers, product import and
  portal management. A notice shows from 7 days before the end; after 7 days' grace new sales stop. Every record stays viewable,
  exportable and uploaded, and nothing is deleted.
- Portal: Devices shows the plan; a device above the plan's limit is refused.
- Update the server before installing this app. No change to printed documents, numbering, totals or stored records.
  `com.universalpos.app` 0.23.0 (25).

## Server — each business's data kept apart (unreleased) — minor

- PostgreSQL itself now refuses one business's rows to another (row-level security on every table). The API, portal, table
  changes and support commands each have their own database login; support commands are written to the audit log.
- `tm-backup.sh restore-account` puts back one business's missing records from a backup.
- No change to the POS app or printed documents.

## 0.22.0 — products and prices from the cloud (unreleased) — minor

- Devices now download products, units, categories, brands and prices from the cloud after each upload, so all
  devices of a business share one catalog. If the same product was changed in two places, the cloud's copy wins and the
  other change is kept in a log on the server. Records that can't be applied yet (for example a barcode already used by
  another product on this device) wait and are shown on the Sync screen.
- Portal: new Products page to change a product's name, receipt name, category, on-sale status and prices for all
  stores or one store. Every change is audited.
- Customers, suppliers, stores, roles and users also reach every device of the business. PINs and passwords never leave a
  device: a person added on another device gets their PIN set once by a manager on each device.
- Portal: new Staff page to change a person's name, store access and roles, disable them or reset their PIN (it then
  stops working on every device), and to change a role's permissions. New Lost edits page lists changes that lost
  against the cloud's copy.
- Server Step 4 (no app change): optional internet access at https://pos.fourseventechnology.com through a Cloudflare
  Tunnel and the POS's own front (`/api`, `/updates`, portal), real client address behind it, weekly offsite backup
  copy, backup warnings on the portal dashboard, UPS safe-shutdown script. Owner steps in
  `deployment/cloud/STEP-4-INTERNET.md`.
- Portal Staff page: add a cashier or staff member (they appear on every device; a manager sets their PIN there) and reset
  a person's password as well as their PIN.
- Each device now also uploads its last receipt, void, return and Z-reading numbers and its grand total. A new counter can
  continue a broken or lost counter's numbering and grand total from the cloud (Settings › Sync), after the old counter is
  blocked on the portal. Its e-journal records where numbering continues. BIR registration is not carried over.
- No change to printed documents or to sales, stock or cash records. `com.universalpos.app` 0.22.0 (24). Minor; the
  restore-from-cloud rule is on the tax practitioner list (COMPLIANCE-PH.md).

## Server — portal reports and monthly file (unreleased) — minor

- The server now files the rest of what devices upload: payments, returns, stock movements, reorder levels, products,
  customers and suppliers with their ledgers, e-wallet services, expenses and Z-readings. Earlier uploads are filed
  when the server updates; nothing has to be uploaded again.
- Portal: dashboard shows gross profit, expenses and payment methods. New Reports page (profit & payments, Z-readings,
  stock and low stock, utang and payables with aging, e-wallet & bills, expenses, carinderia) and a monthly CSV with
  the BIR sales summary columns per store and day.
- No change to the POS app or printed documents.

## 0.21.1 — device app version shown correctly on the portal (unreleased) — minor

- The portal showed the app version a device had when its business was first created (e.g. 0.12.0) instead of the
  version it runs. The app now keeps its own device record at the running version at every start and sends that
  version with each upload; the server updates the device, so the portal shows the new version after an app update.
- Older apps send no version; the server keeps the last one. No change to printed documents. No migration.
  `com.universalpos.app` 0.21.1 (23).

## Server — nightly encrypted backups to the NAS (unreleased) — minor

- Every night at 02:30: database, server settings and portal keys in one file, encrypted with a key kept off the
  server, copied to the NAS `pos` folder (14 daily + 12 monthly) and kept once on the server. Refuses to write when the
  NAS isn't mounted. Weekly restore check into a throwaway database. Restore command saves the current state first.
- No change to the POS app or printed documents.

## Server — Sprint 10 Step 2 part A: owner portal (unreleased) — minor

- Web portal on the office LAN (port 5083): dashboard across stores (sales, discounts, voids, by hour/day, by store,
  by device, needs attention), sales list, devices with Block and new-device codes, set-aside records with retry.
- Sign-in with password + authenticator app; users made on the server; lockout; audit log of every sign-in and action.
- The first-setup page closes once setup is finished, and a session keeps its authenticator sign-in when it is
  rechecked every 30 minutes (security audit, Dec 22).
- Optional **Sign in with Google** for the owner's existing account, off until a Google client is set in the server's
  `.env`. Google never creates an account and never replaces the authenticator code; the first Google sign-in links
  that Google account; `portal-user reset` unlinks it. Needs HTTPS on a real domain (Step 4) or localhost.
- No change to the POS app or to printed documents. Migration `S10_PortalUsers` (cloud, schema `portal`).

## 0.21.0 — Sprint 10 Step 1: automatic upload to the server (unreleased) — minor

- A linked device **uploads its records by itself**: 15 seconds after start, every 2 minutes while open, when the
  network comes back and right after a Z-reading. The whole history of an offline business goes up on first link.
- Batches are **signed with the device key** and checked by the server; an unsigned or wrongly signed batch is refused.
- After a failure the upload waits 30 s, then doubles up to 30 minutes. Records stay on the device until the server
  confirms; a record the server refuses is kept and shown.
- **Settings › Sync with the cloud**: what is waiting, last upload, last problem, Sync now, and the warning time.
  **Home warning** "Not synced with the cloud" when records wait longer than the chosen hours (6/12/24/48/72; default 24).
- Server: processes uploads into cloud sales tables; records from another account or store are parked; admin
  commands `sync status`, `sync parked`, `sync retry-parked`.
- `deployment/cloud/`: Docker setup for the owner's Ubuntu server under its own user `fursevenpos` with rootless Docker,
  LAN only on port 5082.
- Migrations `S10_SyncPush` (device) and `S10_SyncProcessing` (cloud). No change to printed documents.
  `com.universalpos.app` 0.21.0 (22).

## 0.20.1 — Carinderia till apart from Sell (unreleased) — minor

- **Sell** is a plain store till again while food service is on: no menu items, no food buttons, no order type.
- **Carinderia › Take orders / Open orders** open the **Carinderia till**: menu items only, with Dine-in / Take-out /
  Delivery, Orders, Save order, Today's menu and add-ons. Same sales tables, same invoice series and readings.
- The app refuses a dine-in, take-out or delivery sale while food service is off.
- Migration `S8e5_TillTypeIndex` (index on products by type and category). No change to printed documents.
  `com.universalpos.app` 0.20.1 (21).

## 0.20.0 — Carinderia Step 4: delivery channels and food reports (unreleased) — minor

- **Delivery channels** (GrabFood, foodpanda, own rider…), typed in by hand: own item prices, or store price + markup
  rounded up; commission %; the payment method the till picks. Delivery on Sell asks the channel and the app's order
  number, which prints on the bill and receipt. Container charge also on delivery.
- Sales keep the **channel, order number and commission**, and the open order's **guests and server**.
- **Food reports**: order type, delivery channels and commissions, server, hour, best and slowest dishes, service charge
  to distribute, kitchen cancels, sold-out times.
- **Carinderia** sidebar item (between E-wallet & bills and Products, only when food service is on): orders, today's
  menu, menu items, food reports and settings in one place.
- **X/Z-readings**: "BY ORDER TYPE" block with channels, commission, guests and service charge.
- Migration `S8e4_DeliveryFoodReports` (`menu_availability_changes`; sales channel, guests and server columns). The
  sales document gains a "Channel" line on delivery sales and the readings a new block: ask the tax practitioner to
  confirm this is a minor change. `com.universalpos.app` 0.20.0 (20).

## 0.19.0 — Carinderia Step 3: bill, split bill, service charge, SC/PWD for groups, tips (unreleased) — minor

- **Bill** for open orders (BILL, then BILL REPRINT; "BILL - NOT AN INVOICE" and the input-tax note; no series
  number); the order shows "bill printed".
- **Split bill by item**: pay part of an order; each bill is its own sale and number; the last bill closes the order.
  "Split equally" is a payment-screen helper (one sale, several payments).
- **Service charge** (off by default; owner sets %, order types, before/after SC/PWD): its own line from the built-in
  SVCCHG product.
- **SC/PWD for groups**: several beneficiaries on one bill, pro-rata by diners or by ticked items; one register row and
  one signature line per person; take-out/delivery single-meal limit (setting, default 3 items).
- **Cash tips** (off by default): kept in the drawer as a Cash in · Tip line, not a sale.
- Migration `S8e3_BillSplitGroups` (`sale_beneficiaries`; `sales.special_split`, `special_diners`;
  `sale_lines.special_share`). The sales document gains the service charge line and group beneficiary block: ask the
  tax practitioner to confirm this is a minor change. `com.universalpos.app` 0.19.0 (19).

## 0.18.0 — Carinderia Step 2: open orders and kitchen tickets (unreleased) — minor

- **Open orders** (food service): Save order keeps the cart by number and optional name ("#3 Juan", no tables) so
  customers eat first and pay later. Orders list with time open, items, not-sent count and total; open an order to
  add items; Put away clears the till. Paying closes the order with the sale in one transaction.
- **Kitchen tickets** (optional, off by default): Send to kitchen prints only new items, one ticket per station
  (stations by category; printer per station is a device setting: receipt printer or a LAN printer's IP; shown on
  screen when there is no printer). Footer "KITCHEN ORDER - NOT AN INVOICE" / "NOT VALID FOR CLAIM OF INPUT TAX".
- **Cancel a sent item** needs a reason and a manager, prints a CANCEL ticket and is audited; **move** an item to
  another order and **merge** orders.
- Migration `S8e2_OpenOrders` (`open_orders`, `kitchen_tickets`); permissions catalogue v12 (`food.orders`,
  `food.cancel_sent`, `food.split_merge`). Receipts, invoice series, grand total and e-journal unchanged.
  `com.universalpos.app` 0.18.0 (18).

## 0.17.0 — UI polish: sign-in, header, scanning, messages, loading and dates (unreleased) — minor

- **Sign-in and lock screens** redesigned in the same palette, with the app version in the header (one source:
  `ApplicationDisplayVersion`). **Auto sign-in** after a short pause once the PIN is long enough (Security settings,
  per device, Off/1/1.5/2 s); same sign-in check, lockout and audit as the button.
- Short fade from sign-in into Home after the store and permissions are loaded; skipped when animations are off.
- **Header**: live date and time in the store's time zone; **profile menu** with name, role, store, change PIN, lock
  and sign out (asks first).
- **One barcode button** for scanning (camera on phones/tablets; hardware scanners unchanged); separate camera icons
  removed; clear messages when camera permission is denied or there is no camera.
- **Toasts and confirm dialogs** from one shared service; loading spinners on buttons, a loading strip under the
  header and a "taking longer than usual" note.
- **Calendar** on every date field; **purchase order** add item suggests items as you type and has a barcode button.
- No database migration, no new package, no receipt or BIR change. Details and test steps: docs/UI-POLISH.md.
  `com.universalpos.app` 0.17.0 (17).

## 0.16.0 — Sprint 09 backup, restore and move to another device (unreleased) — minor

- **One-file backup** (Settings › Backup, restore and move to another device): everything on the device in one
  `.tmbak` file, encrypted with a passphrase (PBKDF2-SHA256 + AES-256-GCM chunks). Saved to the device's backup folder
  and wherever the user chooses (USB stick, Downloads, Drive, Bluetooth). No internet needed.
- **Move file**: for a new or replacement device; the old device becomes read-only when the file is made (shift must
  be closed), so two devices never sell under the same series.
- **Restore** (also from the first-run screen): *Restore everything* continues the same terminal (series, grand total,
  Z-counter, sales, stock, utang, users, photos); *Copy products, customers and users* makes a new terminal with its own
  series and none of the source's transactions; *Import products* adds a file's products to any business (also another
  account), matching by barcode, SKU then name and never overwriting existing products.
- Restoring an ordinary backup on another device asks for the last receipt and Z-reading numbers the old device
  printed and continues after them; the skipped range is recorded in the e-journal and audit trail. Older backups can
  never go back over numbers a device already issued. A safety copy of the replaced database is kept.
- **Automatic daily backup** (optional, passphrase kept in secure storage, last 7 kept). Home reminds when there is no
  recent backup and shows when a device's data was moved.
- Permissions catalogue v11: `backup.export`, `backup.restore`. No database migration, no new package. Receipts are
  unchanged except the e-journal "NUMBERS SKIPPED AFTER RESTORE" entry after a catch-up (question for the tax
  practitioner in COMPLIANCE-PH.md). `com.universalpos.app` 0.16.0 (16).

## 0.15.0 — header search (unreleased) — minor

- **Search box in the top bar of every signed-in screen** (owner asked Dec 15, 2026). One search finds screens and
  settings ("printer", "utang", "z reading", "gcash", "users"), products (name or SKU), customers, suppliers and the
  store's e-wallet, load and bills services. English and everyday Tagalog words both work ("presyo", "gastos",
  "imbentaryo"). Tap a result to open it; Enter opens the first result, and a scanned barcode opens that product.
- Results follow the user's permissions: a cashier does not see Users, Receipt printer or other screens they cannot
  open, and customers/suppliers only appear for users who may view them. Every screen still checks its own permission.
- Phones (below 600 dp wide): a search button in the top bar opens the box in a row under it. Wide screens show the
  store, clock and user chips from 1360 dp so the box has room.
- No database change, no new package, no receipt or BIR change. `com.universalpos.app` 0.15.0 (15); the owner built a
  local 0.14.0 with the update check, so this is the next number up.

## Unreleased — one-command release upload — minor

- `build/release/Publish-Release.ps1`: version bump, Android + Windows builds, manifest, encrypted upload (FTPS with a
  pinned certificate, or SFTP with a pinned host key; never plain FTP) to the updates folder, then an https check of the
  manifest and installer hashes. Password asked or kept with Windows DPAPI, never in the repo. Build and hosting
  tooling only; the app itself is unchanged. See DEVELOPMENT.md §6c–6d.
- `New-UpdateManifest.ps1`: new `-Platforms` parameter.

## Unreleased — app updates — minor

- **Update available** on Android and Windows: when online, the app reads `https://pos.fourseventechnology.com/updates/manifest.json`
  (on start, every 6 hours and when the internet returns), shows a banner on Home and an *App updates* card in Settings.
  Downloads are checked against the manifest's SHA-256 and size; no downgrades; https only in release builds; selling
  is never blocked. Windows runs the setup silently and reopens the app; Android opens the system installer
  (new permission `REQUEST_INSTALL_PACKAGES`).
- `build/updates/New-UpdateManifest.ps1` prepares the upload folder (installers, `manifest.json`, `.htaccess`).
  Hosted on Hostinger shared hosting until the VPS (docs/DEVELOPMENT.md §6c).

## 0.13.0 — Sprint 08e step 1: carinderia counter (unreleased) — minor

- **Carinderia and restaurant** settings (Settings › Carinderia and restaurant › Food settings): turn food service on,
  default order type (dine-in or take-out), optional take-out container charge, and **add-on groups** (e.g. Rice:
  plain, half, garlic; Spice level; Drink included) with min/max picks, attached to menu items or whole categories.
- New product type **Menu item** (no stock count, SC/PWD 20 % qualified by default) and built-in units ORDER (serving),
  HALF (half order), PLATE, BOWL and GLASS. CSV import accepts type `menu`.
- **Today's menu**: tick each dish available or sold out (one switch per dish, "All available" for the morning).
  Sold-out dishes show SOLD OUT on Sell and cannot be sold.
- **Sell**: Dine-in / Take-out buttons, a **Menu** chip with only available dishes, an add-on picker when a dish has
  add-ons, and a note per line. Priced add-ons are their own lines under the dish ("+ Plain rice"); free choices
  and notes print under the dish ("* walang sibuyas"). Set meals are a menu item with a required add-on group whose
  choices cost ₱0 or extra. Take-out adds the container charge once (can be removed).
- The receipt shows DINE-IN or TAKE-OUT at the top. The series, grand total and e-journal are unchanged; the order
  type and notes are new fields on the document (question for the tax practitioner in COMPLIANCE-PH.md).
- Permissions catalogue v10: `food.menu_availability` (cashiers, managers), `food.settings` (managers).
- SQLite migration `S8e_FoodService` (one new table, three new columns). No new packages. `com.universalpos.app`
  0.13.0 (13).

## 0.12.0 — Sprint 08d e-wallet, load and bills services (unreleased) — minor

- New **E-wallet & bills** screen (menu, and a button on Sell): GCash/Maya cash-in and cash-out, bank transfer
  (InstaPay/PESONet), mobile and GSAT/Cignal load, electric cooperative, water and other bills. Record-only: the store
  does the transfer in its own app and records it with the reference number; no paid agent connection.
- Shows "Collect ₱…" or "Give ₱…", prints a SERVICE ACKNOWLEDGEMENT slip (number masked •••• 1234) and the fee's
  sales document. The principal is never a sale; the fee is sold as the built-in "Service fee" item.
- Fee table (default ₱10 per ₱500 or part for cash-in/out and bank, bills ₱10 up to ₱1,000 then ₱5 per ₱500, load no
  fee) and load commission %, editable under Wallets & fees; cash-out fee taken from the cash given by default.
- Store wallets with running balance, top up / withdraw (through the drawer with a cash slip, or outside), reconcile
  to the app's balance, history; low-balance warning on Home.
- Same-day void with manager approval puts back the drawer and wallet and voids the fee sale. History with search;
  full number for managers only (audited).
- Cash drawer, X- and Z-readings show service cash in/out; new reports: services income, services list, wallet
  balances (CSV export and print).
- Permissions catalogue v9: `services.sell` (cashiers), `services.void`, `services.manage` (managers).
- SQLite migration `S8d_EServices` (three new tables). No new packages. `com.universalpos.app` 0.12.0 (12).

## 0.11.0 — Sprint 08c TindahanMate POS: new name and look (unreleased) — minor

- The app is now called **TindahanMate POS** by Fourseventechnology.com, "Your trusted partner in every sale." App
  id `com.universalpos.app`, data folder and keystore unchanged, so updates keep all data.
- New look in the owner's palette (blue primary, teal, orange for attention, green for payments), Inter font and
  Material Symbols icons bundled; sharper 6–8 px corners; always light.
- Navy sidebar menu and white top bar on every signed-in screen (menu button on narrow screens).
- Home is a dashboard (greeting, today's numbers, quick actions, needs attention, top products); the old Home menu
  moved to a new Settings screen.
- Till: products left, sale right; photo tiles with stock badges; larger Pay and Complete sale buttons.
- Product photo can be taken with the camera (Android permission CAMERA) or chosen from a file.
- Receipts and slips end with a small "TindahanMate POS / by Fourseventechnology.com" software line, after the BIR
  footer. No database change. `com.universalpos.app` 0.11.0 (11).
- Camera barcode scanning on Android phones and tablets: camera button in the Sell scan box, Price check and the
  product barcode boxes; reads 1D barcodes and QR codes and goes through the same path as a hardware scan. New package
  ZXing.Net.Maui.Controls 0.10.4 (MIT, free). Windows keeps using USB/keyboard scanners.
- Deployment testing: Windows installer (Inno Setup, self-contained, unsigned; data in `%LOCALAPPDATA%` survives
  update and uninstall; Windows Release builds no longer trimmed; CI uploads the installer) and signed Android
  release APK scripts (`build/android`, keystore kept outside the repo; CI checks the Release build).

## 0.10.0 — Sprint 08b product setup, labels, Bluetooth printers, discount records (unreleased) — minor

- New products get the next 6-digit SKU and an in-store barcode filled in; the receipt name copies the name until
  edited. All stay editable.
- Barcode label on the product screen (bars, QR code, name, price, SKU): save as a PNG or print on the receipt
  printer; print labels for a whole product list.
- Built-in Philippine brands (291), categories (24 with sub-categories) and 23 extra units, added once; users hide
  what they don't sell.
- Bluetooth thermal printers (Android and Windows), alongside network (LAN/Wi-Fi) printers; printers now print
  barcodes and QR codes with their own commands.
- Optional customer name and ID number for cashier/manager discounts, kept encrypted for internal records only.
- Price check by barcode, SKU or name.
- Labels show the barcode by default (QR code or both on request); product screen and list show stock on hand.
- SQLite migration `S8b_ProductSetup` (additive: three nullable sale columns). New package ZXing.Net (app only).
  Android permission BLUETOOTH_CONNECT. `com.universalpos.app` 0.10.0 (10).

## 0.9.0 — Sprint 08 suppliers, purchases, expenses and reports (unreleased) — minor

- Suppliers (code, contact, terms, TIN encrypted) with CSV import/export and a payables ledger: deliveries on terms,
  payments (from the drawer or by other methods, with a slip), adjustments and reversals; balance always equals the
  ledger. Overpayment shows as a credit.
- Purchase orders: draft, ordered, partly received, received, cancelled; receiving opens a pre-filled delivery; share
  as text. Deliveries pick a supplier and can be paid now or on terms.
- Expenses by category (managers), from the drawer (cash out in the same transaction) or other methods; void within
  the shift; old Sprint 07 expense cash outs can be categorised.
- Owner dashboard (Today, Yesterday, 7 days, 30 days, custom): sales, VAT, discounts, cost of goods, gross and net
  profit, expenses, inventory value, receivables, payables, top products, debtors, payment methods and expenses.
  Reports with CSV export and print. Profit and cost for `reports.profit` only.
- BIR backend reports (sales summary by tax, special discounts, voids, returns, reprints) and the monthly sales
  export per terminal from the Z-readings, zero days included; exports audited.
- Permissions catalogue 8: `suppliers.view`, `suppliers.manage`, `purchases.manage`, `suppliers.pay`,
  `expenses.record`, `expenses.void`, `reports.view`, `reports.profit`, `reports.export`, `bir.reports`.
- SQLite migration `S8_SuppliersExpenses` (additive; backfills `sales.cost_total`). SQLite cache 16 MB.
  `com.universalpos.app` 0.9.0 (9).

## 0.8.0 — Sprint 07 shifts, cash and X/Z readings (unreleased) — minor

- Shifts per terminal: open with the starting cash; selling, voids, returns and utang payments need an open shift
  (setting, on by default). One shared drawer per terminal; the X-reading shows sales per cashier.
- Cash in (change fund) and cash out (pickup, expense, other; manager) with a slip; opening the drawer without a sale
  is a recorded, approved event (manager) that never creates a sale.
- Close the shift with a blind count by bills and coins (or a total); over/short always needs a reason and over
  ₱100 a manager. The X-reading prints on close and can be printed "so far".
- Z-reading (manager) once per business day after all shifts close: gap-free, never-reset Z-counter, previous and
  present grand total, totals since the last Z, breakdown by payment method; reprints marked `REPRINT`; reminder when
  an earlier day has no Z. All slips and readings are in the e-journal.
- Permissions catalogue 7: `cash.shift`, `cash.in`, `cash.out`, `cash.no_sale`, `cash.close_other`,
  `cash.variance_over_limit`, `readings.x`, `readings.z`; upgraded installs get them once.
- SQLite migration `S7_CashSessions` (additive; numbers existing terminal totals). `com.universalpos.app` 0.8.0 (8).

## 0.7.0 — Sprint 06 BIR controls (unreleased) — minor

- Per-terminal, gap-free series numbers (`0000000001` …) for sales, voids and returns, taken in the same
  transaction as the document; a failed sale uses no number. Internal `SAL-`/`VOD-`/`RET-` numbers stay.
- Non-resettable grand total (accumulated net sales) and running totals per terminal: gross, regular and special
  discounts, VAT exemptions, vatable, VAT, exempt and zero-rated sales, voids, returns and counters.
- Hash-chained e-journal of every printed document (sale, void slip, return slip, reprint, payment slip, payment
  void); BIR records screen with search, TXT/CSV export, chain check and the totals.
- Special discounts: SC and PWD 20 % + VAT exemption on items flagged "SC/PWD 20 %", 5 % on basic necessities
  (BNPC) up to ₱2,500 of purchases per week per beneficiary; Solo Parent, NAAC, MOV configured but off. Beneficiary
  ID numbers and TINs encrypted (AES-256-GCM). Discount register with CSV export.
- Buyer name, address and TIN asked (optional) for sales of ₱1,000 or more.
- Returns from the sale screen within 30 days: partial quantities, back on the shelf or damaged, refund in cash,
  the original method or to the customer's account; return slip; manager approval (`sales.return`). A sale with
  returns can't be voided.
- BIR registration screen per terminal (seller, supplier, accreditation, PTU, MIN, serial, footer). Only when every
  field is filled in does the registered layout print; until then the "not yet registered with BIR" header stays.
- Product switches "SC/PWD 20 %", "Basic necessity (BNPC)", "Can be returned", also as CSV columns
  `sc_pwd`, `bnpc`, `returnable`.
- Permissions catalogue 6: `sales.return`, `sales.special_discount`, `bir.settings`, `ejournal.view`,
  `ejournal.export`; upgraded installs get them once.
- SQLite migration `S6_BirControls` (additive). `com.universalpos.app` 0.7.0 (7).

## 0.6.0 — Sprint 05b customers and credit (utang) (unreleased) — minor

- Customers: code (`C0001` …), name, phone, address, notes, credit limit (₱0 = cash only), terms in days, status
  Active / Blocked / Inactive. Cashiers can add a cash-only customer at the till; limits, terms and status need a
  manager. Customer list with balances, available credit, total utang by age, top debtors; CSV import with opening
  balances (all or nothing).
- Charge to account at the till: pick the customer, take an optional downpayment (cash, GCash …) and charge the
  rest. The sale, its stock movements, the ledger line, the customer balance, outbox events and audit are written in
  one transaction. Over the credit limit, a blocked customer or utang past its due date needs a manager
  (`customers.credit_over_limit`); the approver and reason are kept on the charge.
- Append-only customer ledger: charges, payments, sale-void reversals, payment-void reversals and manager
  adjustments; the balance always equals the sum of the ledger. Paying more than the utang leaves an advance
  (never a negative utang).
- Payments on account (full or partial, any method) with a `PAY-…` payment slip; same-day payment void with a
  reason and manager approval (`PVD-…`). Voiding a credit sale reverses its charge.
- Receipts of credit sales show "Charged to account", the customer and the balance after the sale, with a signature
  line. Statement of account for a date range (all / charges only / payments only), printable and saved as CSV.
  Aging: current, 1–30, 31–60, 61–90, over 90 days (from the due date when the customer has terms).
- Home: Customers and utang; managers see a card with total utang and the top debtors.
- New permissions `customers.view`, `customers.add`, `customers.manage`, `customers.charge`,
  `customers.credit_over_limit`, `customers.payment`, `customers.payment_void`, `customers.adjust` (Cashier: view,
  add, charge within the limit, take payments; Manager and Admin: all); upgraded installs get them once.
- SQLite migration `S5b_Customers` (additive).
- `com.universalpos.app` 0.6.0 (6). Still no invoice printing.

## 0.5.0 — Sprint 05 selling (unreleased) — minor

- Till: scan or type (barcode, SKU or name), category chips and product tiles with photo, price, stock and the
  wholesale rule; cart with + / −, units (KG / SACK …), kilo quantities and "₱ amount" entry (₱100 of rice gives the
  kilos, rounded to the unit's decimals), line and sale discounts in ₱ or %, changed prices on products that allow
  it, customer name, hold and resume carts on the device. Stacks the cart above the tiles on narrow screens.
- Quantity price breaks per product unit (append-only, effective-dated, set on the product screen): AUTO uses the
  best break the quantity reaches; WHOLESALE ALL uses each item's first break. Price source kept on every line.
- Payment: cash, GCash, Maya, card, bank transfer, other (configuration), reference number required for non-cash
  except Other, split payments, quick tender +50 / +100 / +500 / +1000 / Exact, change shown big.
- Completing a sale writes the sale, line snapshots (incl. VAT and average cost), payments, one `Sale` stock
  movement per stock line, the outbox event and the audit entry in one transaction; a failure writes nothing.
  Selling below zero is allowed with a warning on the line.
- Discounts above the cashier limit (10 %, configuration), changed prices, voids and reprints need the permission or
  a manager's approval. Same-day void with a reason writes a `VOD-…` document and puts the stock back; the sale
  itself is only marked voided.
- Receipt for 58 mm (32 columns) or 80 mm (48 columns) with `NOT AN INVOICE — SYSTEM NOT YET REGISTERED WITH BIR`
  at the top and bottom, VAT breakdown, payments and change; `REPRINT` with the time on reprints. On-screen
  preview always; network ESC/POS printer (TCP 9100) with optional cash drawer; Printer settings screen.
- Sales list for the day (own sales, or all with `sales.view_all`) with totals by payment method; sale details with
  reprint and void. Home gets a big Sell button and Today's sales.
- New permissions `sales.sell`, `sales.discount`, `sales.discount.over_limit`, `sales.price_override`, `sales.void`,
  `sales.reprint`, `sales.view_all` (Cashier: sell and discounts within the limit; Manager and Admin: all);
  upgraded installs get them once.
- SQLite migration `S5_Sales` (additive).
- `com.universalpos.app` 0.5.0 (5). Still no invoice printing.

## 0.4.0 — Sprint 04 inventory (unreleased) — minor

- Append-only stock ledger per store with balances (on hand, weighted-average cost, value) updated in the same
  transaction; only products of type Stock have stock.
- Stock documents numbered per device: opening stock (only before any movement), deliveries with supplier,
  reference and a cost lot per line, adjustments with a reason (found, damage, spoilage, expired, theft/loss,
  own use, other), open sack / repack (cost moves with the stock), stock counts (all or one category, blind
  option, only differences are posted). Posted documents are corrected by reversal, never edited.
- Adjustments, conversions and counts can't take stock below zero. Reorder level per item with In stock / Low /
  Out status.
- Screens: Stock on hand (search, category, low/out filter, value), item history with reorder level, stock
  documents, document editor, open sack, count sheet. Home gets an Inventory section.
- Catalog CSV gains optional `opening_qty`, `opening_cost` and `reorder_level` columns.
- New units SACK, TRAY, DOZEN, BUNDLE, BOTTLE, CAN. New permissions `inventory.view`, `inventory.receive`,
  `inventory.adjust`, `inventory.count`, `inventory.costs.view` (Admin and Manager all; Cashier view only);
  upgraded installs get them once.
- SQLite migration `S4_Inventory` (additive).
- `com.universalpos.app` 0.4.0 (4). Still no invoice printing.

## 0.3.0 — Sprint 03 product catalog (unreleased) — minor

- Products with SKU, receipt name, type, base unit, tax category, category (3 levels) and brand; pack sizes
  (e.g. 1 BOX = 24 PC); several barcodes per product, unique in the business, GS1 check digits validated,
  in-store EAN-13 generator (prefix 20).
- Prices: VAT-inclusive, append-only and effective-dated, one all-stores list plus per-store overrides,
  scheduled price changes. Tax categories and the 12 % VAT rate are seeded configuration, not code.
- Screens: Products, Product edit, Categories/brands/units, CSV import (checked first, all-or-nothing) and
  export, Price check (replaces the scanner test on Home).
- New permissions `catalog.manage` and `prices.manage` (Admin and Manager); upgraded installs get them once.
- SQLite migration `S3_Catalog` (additive); catalog seeded on first run and on upgrade.
- `com.universalpos.app` 0.3.0 (3). Still no invoice printing.

## 0.2.0 — Sprint 02 identity, access control and device enrolment (unreleased) — minor

- Users, roles and permissions (Owner, Admin, Manager, Cashier, plus custom roles); stores per user.
- Offline sign-in with name tiles or username and PIN; password option; lockout after failed PINs; auto-lock;
  manager approval (single use, expiring) for protected actions; own PIN/password change.
- Business and stores editing, security settings (versioned), read-only audit log viewer.
- First run creates the owner account; Sprint 01 installs are asked for one (data kept).
- Cloud: one-time activation codes, device enrolment with a device key (Android Keystore / Windows CNG),
  10-minute ES256 access tokens, rotating refresh tokens with reuse detection, revocation with read-only grace,
  rate limits, authenticated sync push, server `admin` CLI. "Link to account" on first run and Cloud account screen.
- SQLite migration `S2_Identity`, PostgreSQL migration `S2_DeviceIdentity` (both additive).
- `com.universalpos.app` 0.2.0 (2). Still no invoice printing.

## 0.1.0 — Sprint 01 foundation (unreleased) — minor

- Solution scaffold (.NET 10, central package management, warnings as errors).
- Domain: Tenant, BusinessProfile, Branch, Device; Money/Quantity value objects (4 dp).
- Device: SQLCipher-encrypted SQLite with per-device key in SecureStorage, outbox written atomically with business
  rows, hash-chained append-only audit log, backup before migration.
- Cloud API: `/api/health` (PostgreSQL check), `/health` liveness, idempotent `POST /api/sync/push` into `sync.sync_inbox`.
- MAUI app: First-run ("Start offline" / "Link to account" placeholder) and Home (business, store, pending uploads,
  API status, scanner test). `com.universalpos.app` 0.1.0 (1). No invoice printing.
- Admin portal shell showing Cloud API health.
- CI (build, tests with PostgreSQL, vulnerable-package gate, MAUI Android + Windows build), Dependabot. CodeQL deferred (paid on private repos).
