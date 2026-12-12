# Changelog

Every entry is marked **minor** or **major**. A **major** change to an accredited version needs BIR
re-accreditation (docs/COMPLIANCE-PH.md). Nothing is accredited yet.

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
