# Sprint 05 — Selling: the till, kilo and wholesale prices, payments, receipts

Goal: a cashier can **sell on the device with no internet**: find items by scan, search or photo tiles, sell rice
and feeds by the kilo or by the sack, get wholesale prices automatically when the quantity is reached, take cash
or e-wallet payments with quick tender buttons, print a receipt, and the stock goes down. Every completed sale is
immutable and is written with its stock movements, outbox event and audit entry in one transaction.

This is roadmap **Phase 4a** (`docs/ARCHITECTURE.md` §8) with the bigasan/agrivet additions from
`docs/REFERENCE-BIGASAN-AGRIVET.md` §6 item 2 (tile grid with photos, kilo entry, auto-wholesale, quick tender),
which the owner approved.

**Not in this sprint:** customers, credit sales and utang (Sprint 05b); BIR invoice series, returns/refunds,
SC/PWD and other special discounts, e-journal, grand total (Sprint 06); cash sessions, cash in/out, X/Z readings
(Sprint 07); reports beyond the day's sales list (Sprint 08). Receipts print **`NOT AN INVOICE — SYSTEM NOT YET
REGISTERED WITH BIR`** and never the word "Invoice" until Sprint 06 and the terminal's BIR registration.

## Status

**Approved Dec 12, 2026** with the default answers to all six questions (80 mm + on-screen preview + LAN ESC/POS
printer; several breaks per unit; ₱-amount entry; 10 % cashier discount limit; same-day manager void now;
Cash/GCash/Maya/Card/Bank/Other with references for non-cash). **Built Dec 12** (app 0.5.0): tasks 1–7 and 10 done;
task 8 (owner's PC run) passed on Dec 12 (owner: tested, more real-store testing to follow while Sprint 05b goes ahead); task 9 (Z108) is open. The Sprint 01–04 Z108 checks stay open for the next branch
visit. Standing rule: no paid tools or subscriptions.

## Design summary

| Area | Design |
|---|---|
| Till screen | Left: cart. Right: **search/scan box**, **category chips** (All, Rice, Feeds, ...) and **product tiles** (photo or initials, name, unit badge, stock, price, wholesale rule "≥ 10 SACK ₱1,150"). A scan adds the item at once (a pack barcode adds that pack). Works with the keyboard-wedge scanner and, on Android, the camera scanner. Landscape on Windows, stacked on the Z108's portrait screen. |
| Cart lines | Product, unit (KG / SACK / PC ...), quantity, price, line discount, line total. Tap a line to change quantity, unit or discount, or remove it. Lines are not saved until the sale is completed, except when the cart is held. |
| Kilo entry | Items whose unit allows decimals (KG, L) take quantities like **2.5**. A **"₱ amount"** entry sells ₱100 worth of rice and computes the kilos (rounded to the unit's decimals; the line shows both). Selling by the sack and by the kilo comes out of the same stock (Sprint 03 pack sizes). |
| Prices | Price in force at the store (Sprint 03 lists). New: **quantity price breaks** per product unit (minimum quantity → price, effective-dated, append-only like prices), set on the product screen. **AUTO** mode: a line gets the best break its quantity reaches (e.g. 10 SACK and up at ₱1,150). **WHOLESALE ALL** switch on the cart: every line gets its first break price whatever the quantity. The mode is stored on the sale and the price source on each line. |
| Price override | Only for products marked "Cashier may change the price at the till"; needs `sales.price_override` (manager approval for cashiers). Old and new price are kept on the line and audited. |
| Discounts | Line or whole-sale discount as **₱ amount or %**. Up to a configurable limit (default **10 %** of the line/sale) with `sales.discount`; above it, manager approval. Special discounts (SC/PWD) come in Sprint 06. |
| Payments | Cash, GCash, Maya, card, bank transfer, other (the list is configuration). Non-cash needs a reference number (configurable). **Split payment** (part cash, part GCash). **Quick tender** buttons **+₱50 / +₱100 / +₱500 / +₱1,000 / Exact**; change shown big. Cash drawer opens on cash payment if a drawer is set up. |
| Completing a sale | One transaction: `sales` + `sale_lines` (snapshots of name, SKU, unit, quantity, price, price source, discount, tax category and rate, VAT amounts, average cost at the time for COGS) + `sale_payments` + one `Sale` stock movement per line through the Sprint 04 ledger + outbox event + audit. Sale number per device, e.g. `SAL-1A2B3C4D-000123` (not the BIR series; that comes in Sprint 06). |
| Stock below zero | A sale may take stock below zero with a warning on the line ("only 3 KG on hand"), so the till never blocks a customer (owner's answer in Sprint 04). The count fixes it later. Non-stock items and services never touch stock. |
| Tax on the receipt | VAT-inclusive prices; VATable sales, VAT amount, VAT-exempt and zero-rated totals computed per line from the snapshot tax rate (configuration, not code). |
| Hold / resume | **Hold** puts the cart aside (e.g. customer goes to get money) and starts a new one; held carts are listed and resumed on the same device. Held carts are drafts: no stock movement, no number. |
| Void a completed sale | Manager only (`sales.void`, approval for cashiers), same day, with a reason. Writes a **void document** with its own number (`VOD-…`) that references the sale and puts the stock back; the original sale is never changed. In Sprint 06 this becomes the BIR void series. Returns/refunds wait for Sprint 06. |
| Receipt | Rendered as text lines for the configured paper width (**58 mm = 32 chars, 80 mm = 48 chars**): business name, address, TIN line from the business profile, sale number, date/time, cashier, lines (qty × price, wholesale marked), discounts, VAT breakdown, total, payments, change, footer text. Header **`NOT AN INVOICE — SYSTEM NOT YET REGISTERED WITH BIR`**. **Reprint** needs `sales.reprint` (approval), prints `REPRINT` with the reprint time, and is audited. |
| Printers | Behind `IReceiptPrinterService`: (1) **on-screen preview** (always available, also for testing); (2) **network ESC/POS printer** (TCP port 9100, most thermal printers with LAN); (3) the Z108 built-in printer through the ZCS SDK when it arrives (Sprint 01 open item). Printer choice, paper width and drawer in a Printer settings screen (`settings.edit`). Printing never blocks the sale: a failed print shows a reprint button. |
| Product photos | Optional photo per product (pick a file on Windows, file or camera on Android), resized to 256×256 JPEG and kept in the app's data folder; the product row stores the file name. Synced later with the server phase. |
| Sales list | Today's sales on this device (and all devices' sales once sync exists): number, time, total, payment, cashier; open one to see it, reprint or void. Totals for the day by payment method. |
| Permissions | New: `sales.sell` (Cashier, Manager, Admin), `sales.discount` (up to the limit; above it approvable), `sales.price_override` (approvable), `sales.void` (approvable), `sales.reprint` (approvable), `sales.view_all` (see other users' sales; Manager, Admin). Existing installs get them once (permission catalogue upgrade). |
| Speed | Scan to line under **100 ms**; complete a 20-line sale (with stock movements, outbox, audit) under **300 ms** on SQLite with 20,000 products. |

### Database changes (SQLite migration `S5_Sales`, additive)

`sales` (number, branch, device, user, status Completed/Voided, price mode, totals, VAT totals, customer name
text, occurred_at), `sale_lines` (snapshots as above), `sale_payments` (method, amount, reference, tendered,
change), `sale_voids` (number, sale, reason, approved_by), `held_carts` (JSON of the cart, device, user),
`product_price_breaks` (list, product, unit, min quantity, price, effective_from), `payment_methods`
(configuration), `products.image_file`. Indexes: (branch, occurred_at) on sales; unique number per device.

### Affected projects

Domain (sale, lines, payments, void, price breaks, tax computation), Application (checkout service, pricing,
discount rules, receipt rendering, queries), Infrastructure.Sqlite (configurations, repositories, migration), App
(till, payment, sales list, printer settings, product photo and price breaks on the product screen, ESC/POS
network printer, preview printer), tests. No new NuGet packages expected (ESC/POS over a TCP socket is a few
lines of our own code; image resizing uses MAUI graphics).

## Tasks

- [x] 1. **Domain.** Sale with lines, payments and totals; immutable after completion; void document; price
        breaks (effective-dated); VAT computation per line from the snapshot rate; discount limits. Unit tests.
- [x] 2. **Pricing.** Price resolver with breaks and price mode (AUTO / WHOLESALE ALL); ₱-amount to quantity for
        decimal units; overrides with approval.
- [x] 3. **Application.** Cart service (add by barcode/search, change, remove, hold, resume), complete sale
        (sale + stock movements + outbox + audit in one unit of work), void, reprint, queries (day's sales, sale
        details, held carts). Permissions and the one-time upgrade.
- [x] 4. **Receipt.** Text renderer for 32/48 columns with the `NOT AN INVOICE` header (compliance test that the
        word "Invoice" alone is never printed), preview printer, network ESC/POS printer, printer settings.
- [x] 5. **Infrastructure.Sqlite.** Configurations, repositories, migration `S5_Sales`; upgrade test from S4;
        rollback test (a failure writes nothing); performance test (20-line sale under 300 ms).
- [x] 6. **App screens:** Till (tiles, chips, search/scan, cart, kilo and ₱-amount entry, AUTO/WHOLESALE ALL,
        discounts, hold/resume), Payment (methods, split, quick tender, change), Receipt preview, Sales list and
        sale details (reprint, void), Printer settings; product screen gets **photo** and **price breaks**.
        Home gets a big **Sell** button.
- [x] 7. **Tests and build.** Unit tests for prices, breaks, discounts, VAT, change; integration tests on SQLite;
        view models compile-checked; CI green.
- [x] 8. **Run on the owner's PC** (Dec 12; real-store testing continues). Sell rice by the kilo and by ₱ amount, a sack sale that reaches the wholesale
        break, WHOLESALE ALL, a discount needing approval, split cash + GCash, quick tender and change, hold and
        resume, receipt preview, a void; stock and sales list are right.
- [ ] 9. **Z108 (next branch visit).** Scanner, portrait layout, built-in printer once the ZCS SDK is here.
- [x] 10. Docs: `DATABASE.md` S5 marks, `CHANGELOG.md` 0.5.0 (minor), receipt layout, files changed.

## As built

- **Domain** (`Domain/Sales`): `Sale` with owned `SaleLine`s and `SalePayment`s, `SaleMath` (centavo rounding, ₱/%
  discounts, sale discount shared pro rata with the last line taking the rounding, VAT = net × rate / (1 + rate)
  per line from the snapshot rate), tenders applied non-cash first then cash (excess cash = change), `SaleVoid`,
  `HeldCart`, `PriceBreak` + `PriceBreaks.InForce/Apply`, `SalesSettings` (payment methods, discount limit, footer),
  `Product.ImageFile`. Permissions catalogue version 4 adds seven `sales.*` keys (one more than planned:
  `sales.discount.over_limit`, so "discount within the limit" and "above the limit" are separate rights).
- **Application** (`Application/Sales`): `CartPricer` prices every cart change from the database (store price,
  breaks of the default list, mode, overrides, discounts, VAT, stock warnings); `TillService` (tiles, categories,
  scan by barcode or SKU, ₱-amount to quantity, payment methods); `CheckoutHandler` (complete, void, receipt,
  reprint, hold, resume); `SalesQueries` (day list with totals by method, details); `ProductSalesSetupHandler`
  (price breaks, photo); `ReceiptBuilder` (32/48-column text, ESC/POS-safe ASCII). One approval covers a sale: it is
  asked for the strongest missing right and the approving manager must hold the others.
- **SQLite**: migration `S5_Sales` (`sales`, `sale_lines`, `sale_payments`, `sale_voids`, `held_carts`,
  `product_price_breaks`, `products.image_file`); sales settings as `business_settings` key `sales`.
- **App**: Till page (tiles, chips, cart, line editor, wholesale switch, sale discount, customer, hold/held carts,
  payment panel with quick tender and split, done panel with change and the receipt preview), Sales, Sale details
  (reprint, void with reason), Printer settings (preview only / network printer, 58/80 mm, drawer, test page,
  needs `settings.edit`), product screen gets wholesale price breaks and a photo (resized to fit 256×256 JPEG in the
  app data folder). `ConfigurablePrinter` replaces the no-op printer; printing never blocks a sale.
- **Tests**: Domain 112, Application 101 (15 new sales tests), Infrastructure SQLite 41 (sale round trip with void,
  a failure writes nothing and does not use up the number, held carts/photos, upgrade from S4 adds tables and
  permissions once, 20-line sale with 20,000 products under 300 ms).

## How to test on the PC (task 8)

1. `git pull`, rebuild, run. Home shows **Version 0.5.0** and a green **Sell** button.
2. On rice (base KG, SACK = 25 KG): open the product, set a SACK price (e.g. 1,200) and in **Wholesale prices**
   choose SACK and enter 10 → 1,150. Optionally choose a photo.
3. **Sell** → tap the rice tile, tap the line, type 2.5 and Apply (125.00); or clear the quantity and type ₱100 in
   "₱ amount" and Apply (2 KG at ₱50).
4. Add rice as SACK (tap the line, choose SACK) and set 10: the price turns 1,150 ("wholesale"). Set 9: back to
   1,200. Turn on **Wholesale all** with 1 SACK: 1,150.
5. Sign in as a cashier, give a 15 % discount → the manager approval screen appears at Pay; 10 % goes through.
6. **Pay** → GCash 500 with a reference + Cash with **+1000**, **Complete sale** → the change shows big and the
   receipt preview has `NOT AN INVOICE — SYSTEM NOT YET REGISTERED WITH BIR`.
7. **Hold** a cart, start another sale, then **Held carts → Resume**.
8. **Sales** (top right or Home) → open a sale → **Reprint** (marked REPRINT) and **Void sale** with a reason
   (manager approval for a cashier). Stock on hand goes back up; the sale shows VOIDED.
9. Stock on hand for rice went down by what was sold. Optional: **Receipt printer** → Network printer with the
   printer's IP, port 9100, then **Print a test page**.

## Acceptance criteria (all must pass before Sprint 05b)

- Build 0 warnings / 0 errors, all tests pass, CI green.
- A device upgraded from Sprint 04 keeps all its data; new permissions are added once.
- A completed sale, its stock movements, outbox event and audit entry are written in one transaction; a failure
  writes nothing (proven by tests). Completed sales are never changed; a void is a separate document.
- Prices: AUTO applies the right break at the threshold, WHOLESALE ALL applies break prices to every line;
  kilo and ₱-amount entry give the right quantity and total (proven by tests).
- Discounts above the limit, price overrides, voids and reprints need the permission or a manager's approval.
- Receipts print `NOT AN INVOICE — SYSTEM NOT YET REGISTERED WITH BIR` and never "Invoice" or "Official Receipt".
- Selling works with the internet off; stock on hand goes down by the sold quantities.

## Open questions for the owner

Defaults are used if you approve without answering.

1. **Printer:** which printer will you use on the Windows PC (a LAN/USB thermal printer, or none for now) and is
   the paper **58 mm or 80 mm**? Default: **80 mm**, on-screen preview plus a LAN (network) ESC/POS printer; USB
   and Bluetooth printers later if you need them.
2. **Wholesale prices:** several price breaks per unit (e.g. 10+ sacks ₱1,150, 50+ sacks ₱1,120) — default — or
   one wholesale price and threshold like the spreadsheet?
3. **Sell by ₱ amount** for kilo items ("₱100 worth of rice"): default **yes**.
4. **Discount limit** a cashier may give without a manager: default **10 %**; price overrides always need a manager.
5. **Void after a sale:** manager-approved, same-day void with stock back now (default), with returns and BIR
   void series in Sprint 06? Or wait for Sprint 06 for all corrections?
6. **Payment methods:** Cash, GCash, Maya, Card, Bank transfer, Other (default). Is a reference number required
   for GCash/Maya/bank? Default: **yes**.
