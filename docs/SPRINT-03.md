# Sprint 03 — Catalog: products, barcodes and prices

Goal: the owner can build the store's **product catalog on the device, with no internet**. That means
products with categories and brands, units and pack sizes, barcodes, VAT treatment, and prices (one
business-wide price list, optional store prices, and future-dated price changes). Scanning a barcode on the
Z108 or the Windows PC finds the product and its current price in well under a second. A catalog can be
exported to CSV and imported on another device, so several devices in one store can share products before
cloud sync exists.

This is roadmap **Phase 3a** (`docs/ARCHITECTURE.md` §8), the first sprint of the offline-app track. Selling,
stock quantities and receipts come in the next sprints and are **not** started here.

**Not in this sprint:** stock quantities, stock ledger and costing (Sprint 04); cart, payments, receipts and
invoices (Sprints 05–06); special discounts and customers (Sprint 06); promotions; variants with attributes
(size/colour; see open question 1); scale-embedded barcodes (open question 3); camera scanning; anything on
the server (catalog sync is Phase 6–7, central catalog management Phase 8).

## Status

Approved by the owner with the default answers (Dec 12, 2026): no variants, VAT-inclusive prices, no scale
barcodes, 32-character receipt names, about 20,000 products, VAT-registered. Built Dec 12 on PR 3's branch
(tasks 1–8 and 11). **Accepted on the owner's Windows PC (Dec 12):** products, price check, scheduled prices,
CSV import/export and the cashier permission check all tested good. The Z108 check (task 10) stays open for the next branch visit.
Standing rule: no paid tools or subscriptions.

### As built (differences from the plan)

- **CSV import is all-or-nothing**: a file with any wrong row imports nothing and lists every problem by line.
  This is stricter than "import the valid rows after confirming" and avoids half-imported catalogs; say if you
  prefer the other way.
- **Store prices** are set on the product screen with "Only for this store", for the store the device belongs
  to. Setting another store's prices from one place comes with the central portal (Phase 8).
- The product list filters by text and "show inactive"; the category filter exists in the lookup but has no
  picker on the screen yet.
- The device database holds one business, so barcodes are unique across the whole local table; the cloud
  schema will use (tenant, barcode) in Phase 6.
- Generated in-store barcodes are random EAN-13 codes with prefix 20 (checked against this device's catalog),
  so two offline devices are very unlikely to clash; the server will reject a real clash when sync arrives.

### How to test on the PC (task 9)

1. `git pull`, then rebuild and run the Windows app (see `docs/DEVELOPMENT.md`). Startup upgrades the database
   (a `.bak` copy is made first) and seeds units, tax categories and the price list.
2. Home → **Products and prices** → **Add product**: SKU, name, base unit, tax, optional barcode (or **Make a new barcode**)
   and price. Save, then add a BOX pack size, a BOX barcode and a BOX price on the same screen.
3. Add one product with base unit **KG** (sold by weight).
4. Set a price with **Start on a later date** and check it shows under the unit as scheduled.
5. Home → **Price check**: type or scan a barcode and press Enter; an unknown code offers **Add a product with
   this barcode**.
6. Home → **Import or export products (CSV)**: export, edit the file in Excel (add rows), choose it, read the
   preview, import. Try a file with a wrong unit to see the problem list (nothing is imported).
7. Sign in as a cashier: price check works; changing a price asks for a manager's PIN.

## Design summary

| Area | Design |
|---|---|
| Product | SKU (unique per business, 1–30 chars), name (≤ 120), **receipt name** (≤ 32 so it fits a 58 mm line; open question 4), category, brand, base unit, tax category, type (`Stock`, `NonStock`, `Service`), flags: active, sold by weight/decimal quantity (follows the unit's decimals), price can be changed at the till (with approval later). Master data: versioned (`row_version`), never hard-deleted (deactivate). |
| Categories | Tree up to 3 levels (e.g. Beverages › Soft drinks › Cola). Brands: flat list. |
| Units | Business-wide list with decimal places 0–3 (seeded: PC, PACK, BOX, CASE, KG, G, L, ML). Per product **pack sizes**: e.g. 1 BOX = 24 PC, each with its own barcode and price. Quantities stay `decimal` (scaled long on SQLite). |
| Barcodes | Several per product, each tied to one of its units (PC barcode, BOX barcode). Unique per business. EAN-13 / EAN-8 / UPC-A check digits validated when the code has that shape; other codes (Code 128, internal) accepted as text. "Generate" makes an in-store EAN-13 from the 20–29 prefix range, unique on this device. |
| Tax | Tax categories `VAT`, `VAT_EXEMPT`, `ZERO_RATED` with **effective-dated rates as configuration** (VAT 12 % from the configured date), never constants in code. Prices are **VAT-inclusive** (shelf price) by default; the VAT breakdown is computed at sale time (Sprint 05). A non-VAT business setting makes every product non-VAT on receipts. |
| Prices | Price lists: one **Default** (all stores) plus optional **store** lists that override it. A price row = product + unit + list + amount + `effective_from`. Rows are append-only: a price change adds a row (history kept, future-dated changes allowed). Current price = latest row with `effective_from ≤ now` in the store list, else the default list. Money is `decimal(19,4)` (scaled long on SQLite). |
| Lookup | `IProductLookup`: by barcode (exact, indexed) → product, unit, quantity per unit, current price, tax category; by text (SKU prefix or name contains, normalised for case and accents, top 50). Target < 100 ms on 20,000 products on the Z108. |
| Permissions | New keys: `catalog.manage` (products, categories, brands, units, barcodes), `prices.manage` (approvable). Defaults: Admin both, Manager both, Cashier none. Every signed-in user can **view** products and use price check. |
| CSV | Export: products with barcodes, pack sizes and default prices (UTF-8, header row). Import: preview first (new / changed / errors per row), then apply in one transaction; matching by SKU; never deletes. Same format works for Excel. Template file in `docs/`. |
| Sync readiness | Every create/change writes its outbox event in the same transaction (`ProductCreated`, `ProductUpdated`, `BarcodeAdded`, `PriceSet`, ...). Payloads carry `row_version` for server-wins later. |

### Database changes (SQLite migration `S3_Catalog`, additive)

`categories`, `brands`, `units_of_measure`, `tax_categories`, `tax_rates`, `products`, `product_units`
(pack sizes), `product_barcodes`, `price_lists`, `product_prices`. Indexes: unique (tenant, sku), unique
(tenant, barcode), (product, unit, list, effective_from), normalised-name index for search. The existing
`devices`/`users` tables are untouched. PostgreSQL gets the same tables only in Phase 6.

### Affected projects

Domain (catalog entities and rules), Application (use cases, lookup, CSV import/export, permissions),
Infrastructure.Sqlite (configurations, repositories, migration), App (screens), tests. No new NuGet packages
expected (CSV is simple enough to read and write ourselves, which avoids a dependency); if one becomes
necessary it will be explained first.

## Tasks

- [x] 1. **Domain — catalog.** `Product`, `ProductUnit`, `Barcode` (check-digit rules), `Category` (depth
        ≤ 3, no cycles), `Brand`, `UnitOfMeasure`, `TaxCategory`/`TaxRate` (effective-dated), `PriceList`,
        `ProductPrice` (append-only). Unit tests for every rule.
- [x] 2. **Application — management use cases.** Create/update/deactivate products, categories, brands,
        units; add/remove barcodes and pack sizes; set price (now or future date) per list and unit; store
        price lists. Each checks its permission, writes outbox + audit in one unit of work.
- [x] 3. **Application — lookup and price check.** `IProductLookup` (barcode, text search, current price
        resolution with store override and effective dates). The keyboard-wedge scanner feeds it.
- [x] 4. **Application — CSV import/export.** Parser with quoted fields, preview result with per-row errors,
        apply in one transaction, export. Tests with good, bad and mixed files.
- [x] 5. **Configuration.** Seed units, tax categories and the VAT rate on first run and for upgraded
        installs (in the same transaction as the migration's data step). Business setting: VAT-registered
        yes/no (default yes, per `CLAUDE.md` §6).
- [x] 6. **Infrastructure.Sqlite.** Configurations, repositories, indexes, migration `S3_Catalog`; upgrade test
        from the S2 schema; lookup performance test with 20,000 products.
- [x] 7. **App — screens** (800 × 1280 portrait and the Windows window):
        - **Products**: search box that also accepts a scan, list with name, SKU and price, filter by
          category, show inactive.
        - **Product edit**: details, category/brand pickers, tax category, pack sizes, barcodes (add by
          scanning, generate, remove), prices per unit (current + scheduled), deactivate.
        - **Categories**, **Brands**, **Units** (simple lists with add/edit).
        - **Store prices**: choose a store, set prices that differ from the default.
        - **Import / export CSV** with the preview screen.
        - **Price check** (replaces the scanner test on Home): scan → name, unit, price; unknown barcode
          → "Not found" with "Add product" for users with `catalog.manage`.
- [x] 8. **Tests and build.** Unit tests for rules, integration tests on SQLite (migration, lookup,
        import), app view models compile-checked; CI green.
- [x] 9. **Run on the owner's PC.** Add 10 products by hand (one by weight, one with a BOX pack size),
        scan or type barcodes, change a price with a future date, import a 200-row CSV, export it, check
        price check speed.
- [ ] 10. **Z108 (next branch visit).** Same checks with the built-in scanner, plus the Sprint 01/02
        deferred device checks.
- [x] 11. Docs: `DATABASE.md` S3 marks, CSV format in `docs/CATALOG-CSV.md`, `CHANGELOG.md` 0.3.0 (minor),
        files changed.

## Acceptance criteria (all must pass before Sprint 04)

- Build 0 warnings / 0 errors, all tests pass, CI green.
- A device upgraded from Sprint 02 keeps all its data; units, tax categories and VAT rate are seeded once.
- Products, barcodes, pack sizes and prices can be created and changed with no internet; each change has an
  outbox event and an audit entry in the same transaction (proven by tests).
- A barcode can belong to only one product in the business; invalid EAN/UPC check digits are refused.
- The current price follows the store list, then the default list, and respects `effective_from`; old
  prices are never changed or deleted (proven by tests).
- No tax rate or VAT percentage is a constant in code.
- A cashier can view and price-check but cannot change products or prices; a manager approval lets a
  cashier change a price once (proven by tests).
- Barcode lookup returns in < 100 ms with 20,000 products (test on the PC; checked on the Z108 at the next
  visit).
- CSV export → import on a fresh device reproduces the catalog; a file with errors changes nothing until
  the owner confirms the valid rows.

## Open questions for the owner

1. **Variants** (one product in several sizes or colours with one parent): needed for your stores? Default:
   no; each size is its own product with its own SKU, which is how most small PH stores work.
2. **Prices include VAT?** Default: yes, shelf prices are VAT-inclusive.
3. **Weighed items with scale labels** (barcodes starting with 2 that carry the weight or price): do you use a
   label scale? Default: not now; weighed items are entered by quantity.
4. **Printer width** (58 or 80 mm) decides the receipt-name length: 32 characters for 58 mm, 42–48 for 80 mm.
   Default: 32.
5. **How many products** do you expect per store (hundreds or tens of thousands)? It sets the size of the
   performance test. Default: up to 20,000.
6. **Are you VAT-registered?** Still the default from Sprint 01: yes. Non-VAT changes what receipts show.
