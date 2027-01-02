# UniversalPOS — Architecture

Status: **final for v1** (consolidated from the planning conversation of Dec 2026).

## 1. System overview

```
┌──────────────────────────── Store 1 ────────────────────────────┐   ┌──── Store 2 ────┐
│  Android POS (MAUI)      Android POS (MAUI)      Windows POS     │   │  Android POS ... │
│  SQLite (operating DB)   SQLite                  SQLite          │   │  SQLite          │
│  scanner + printer       scanner + printer       USB scanner/ESC │   │                  │
└──────────┬──────────────────────┬─────────────────────┬──────────┘   └────────┬─────────┘
           │ HTTPS when online (push outbox / pull by cursor)                    │
           ▼                                                                     ▼
   ┌──────── UniversalPOS Cloud — Hostinger Ubuntu VPS — pos.fourseventechnology.com ─────────┐
   │  Nginx → ASP.NET Core Cloud API  (auth, devices, sync, monitoring, update manifest)  │
   │          Hosted background jobs   (projections, backups, notifications)              │
   │          PostgreSQL (private, never exposed on 5432)                                 │
   │          Blazor monitoring portal (owner / admin / branch manager)                   │
   └──────────────────────────────────────────────────────────────────────────────────────┘
                                ▲
     GitHub private repo → GitHub Actions (build, test, sign) → release + update manifest
```

### Behaviour by situation

| Situation | Behaviour |
|---|---|
| No internet | Device sells, scans, prints, updates local inventory. Everything goes to SQLite + outbox |
| Internet returns | App detects that the **API** is reachable (not just Wi-Fi), pushes outbox in batches, pulls updates by cursor |
| Manual | "Sync now" button and a visible sync status (last sync time, pending count, errors) |
| Monitoring | Portal shows data that has reached the cloud; offline devices show their last-synced state |
| Store 1 ↔ Store 2 | Shared master data replicates through the cloud. Inventory never merges; moving stock is a tracked transfer |
| App update | When online, app checks the manifest, user approves, package signature verified, DB backed up, migrations applied |

## 2. Solution layout (v1)

```
UniversalPOS/
├── UniversalPOS.slnx                 (.NET 10 `dotnet new sln` default; VS 2026 opens it)
├── global.json  Directory.Build.props  Directory.Packages.props  .editorconfig  .gitignore
├── src/
│   ├── Core/
│   │   ├── UniversalPOS.Domain/            entities, value objects (Money, Quantity), enums, rules
│   │   ├── UniversalPOS.Application/       use cases, validators, abstractions (repos, sync, hardware, clock)
│   │   └── UniversalPOS.Contracts/         API + sync DTOs shared by app and server
│   ├── Infrastructure/
│   │   ├── UniversalPOS.Infrastructure/          shared: sync engine core, HTTP client, resilience,
│   │   │                                         SelfOrdering (kiosk and phone page, till server, link to the server; SPRINT-19.md)
│   │   ├── UniversalPOS.Infrastructure.Sqlite/   device DbContext, migrations, repositories, outbox writer
│   │   └── UniversalPOS.Infrastructure.Postgres/ cloud DbContext, migrations, repositories, inbox processor
│   ├── Clients/
│   │   ├── UniversalPOS.App/               .NET MAUI (Android + Windows); Platforms/* hold hardware impls
│   │   └── UniversalPOS.Admin/             Blazor monitoring portal
│   └── Servers/
│       └── UniversalPOS.Cloud.Api/         ASP.NET Core API + hosted background services
├── tests/
│   ├── UniversalPOS.Domain.Tests/
│   ├── UniversalPOS.Application.Tests/
│   ├── UniversalPOS.Infrastructure.Tests/   (SQLite in-memory + Testcontainers PostgreSQL)
│   └── UniversalPOS.Api.Tests/
├── deployment/  (docker-compose for cloud, nginx, backup scripts — later)
├── .github/workflows/  (ci.yml now; release.yml later)
└── docs/
```

A separate `Worker` project is deferred; run background jobs as hosted services inside Cloud.Api until load
justifies splitting.

### Reference direction

```
Application → Domain, Contracts
Infrastructure → Application, Domain, Contracts
Infrastructure.Sqlite → Infrastructure, Application, Domain
Infrastructure.Postgres → Infrastructure, Application, Domain
App → Application, Contracts, Infrastructure, Infrastructure.Sqlite      (never Postgres)
Cloud.Api → Application, Contracts, Infrastructure, Infrastructure.Postgres
Admin → Contracts (talks to Cloud.Api over HTTP)
```

## 3. Hardware abstraction

```csharp
public interface IBarcodeScannerService
{
    event EventHandler<BarcodeScannedEventArgs> BarcodeScanned;   // Code, Symbology, Source
    Task InitializeAsync(CancellationToken ct = default);
    Task StopAsync();
}

public interface IReceiptPrinterService
{
    Task<PrinterStatus> GetStatusAsync(CancellationToken ct = default);
    Task PrintReceiptAsync(ReceiptDocument receipt, CancellationToken ct = default);
    Task PrintTestPageAsync(CancellationToken ct = default);
    Task OpenCashDrawerAsync(CancellationToken ct = default);
}
```

- `ReceiptDocument` is a device-neutral model (lines, alignment, bold, QR/barcode, cut) built from a
  configurable template (paper 58 mm / 80 mm, store header, footer).
- Implementations live in `UniversalPOS.App/Platforms/Android` and `/Windows` and are selected by
  device settings: `KeyboardWedgeScanner`, `CameraScanner` (ZXing.Net.MAUI), `EscPosBluetoothPrinter`,
  `EscPosNetworkPrinter`, `EscPosUsbPrinter`, and `<Vendor>TerminalPrinter/Scanner` once the model is known.
- Primary device: **ZCS Z108** — vendor SDK wrapped by a slim Android binding project
  (`UniversalPOS.Hardware.Zcs.Android`); details in `docs/HARDWARE-Z108.md`.
- POS behaviour: a scan finds the product and adds it to the cart; repeat scans increment quantity;
  unknown barcodes can be assigned to a product with permission; reprints need permission and are audited.

## 4. Multi-store data rules

| Data | Scope across the account's stores |
|---|---|
| Products, categories, barcodes, units | Shared (tenant) |
| Prices | Tenant price list, optional branch-specific price list |
| Customers, suppliers | Shared, configurable |
| Sales, cash sessions, expenses | Per branch, consolidated for reports |
| Inventory | Per branch (and warehouse). Never combined |
| Stock transfers | Shared document: dispatch at source, receipt at destination, each posts its own movement |
| Users / employees | Account-wide with per-branch access; permissions checked for the active branch |

Two stores that are both offline cannot exchange data; they converge when each reaches the cloud.

## 5. Sync protocol

- Device → cloud: `POST /api/sync/push` with a batch of outbox events
  `{event_id, event_type, aggregate_id, schema_version, occurred_at, payload}`. Server writes to
  `sync_inbox` keyed by `event_id`, processes idempotently, returns per-event ack/reject.
- Cloud → device: `GET /api/sync/pull?stream=<name>&after=<cursor>` returns changes for the device's
  tenant and branch with the new cursor.
- Device identity (Sprint 02): `POST /api/devices/enrol` (activation code + public key → device id and
  tokens), `POST /api/devices/token/nonce` and `POST /api/devices/token` (rotating refresh with a signed
  nonce), `GET /api/devices/me` (status). Revocation is a server-side admin command until the portal exists.
  `POST /api/sync/push` needs a device access token.
- Shared stock (Sprint 20): `GET /api/sync/pull/stock?after=` (the store's stock changes and low-stock levels), `GET /api/sync/pull/stock/totals`
  (daily check), `GET /api/sync/tills`, and `GET /api/sync/changes?token=`, which waits up to 20 s and says only that there is something to fetch.
- Last-piece check (Sprint 21): `PUT /api/sync/holds` (what this till's cart holds and what it sold; the answer says what is free) and
  `PUT /api/sync/last-piece` (the store's setting). The rules come down with `pull/stock`. Tills use it through `ILastPieceDecider`, so a store host on
  local Wi-Fi can answer later.
- QR orders (Sprint 48): `POST /api/storeorders/till` (the ordering counter waits up to 20 s for customers' calls and brings its answers) and `PUT /api/storeorders/holds`.
  Customers use `/s/…` and `/o/…` on the ordering address only. The calls wait in the memory of the one API process, as for the food menu.
- Planned: `GET /api/sync/status`,
  `GET /api/monitoring/{dashboard|sales|inventory}`, `GET /api/updates/latest`.
- Transport-agnostic core: the same push/pull contract can later run against a store-host device on
  local Wi-Fi.

## 6. Invoice numbering (BIR)

Each registered terminal (one MIN) owns gap-free, zero-padded series kept in `invoice_series` on the
device: `INV` 000000000001…, `VOID` and `RTN` (returns/refunds) series separately. Branch and terminal
codes print beside the number, not inside it. Offline devices never collide because series are per
terminal. The UUID remains the database key. Numbers, the accumulated grand total and the Z-counter are
synced to the cloud; a terminal that lost its database restores them before issuing invoices. Details in
`docs/COMPLIANCE-PH.md`.

## 7. Updates and releases

1. Push to `main` → `ci.yml` builds and tests.
2. Tag `vX.Y.Z` → `release.yml` builds a signed Android APK/AAB and a signed Windows MSIX, publishes them
   to `https://pos.fourseventechnology.com/updates/` (see `docs/DEPLOYMENT.md`), and writes the update manifest (version, channel, URLs, SHA-256, min schema version).
3. App (online) calls `/api/updates/latest`, shows "Update available", downloads, verifies hash/signature,
   backs up SQLite, installs. Android needs the user's install approval (`REQUEST_INSTALL_PACKAGES`) unless
   distributed through Google Play or an MDM. Channels: development, beta, stable.
4. Signing keys live only in GitHub Actions secrets.

## 8. Roadmap

**Order decided by the owner (Dec 12, 2026): the complete offline app on Android and Windows first, then the
server** (sync processing, monitoring portal, central management). Phase numbers are kept so references
elsewhere stay valid; the table is in build order. A sprint starts only after the sprint before it passes
its acceptance criteria. Standing rule: **no paid tools or subscriptions**. Bigasan/agrivet features from
`docs/REFERENCE-BIGASAN-AGRIVET.md` §6 were added to Sprints 04, 05 and the new 05b (owner, Dec 12, 2026).

**Offline app track**

| Order | Phase | Deliverable | Sprint |
|---|---|---|---|
| 1 | 1 | Solution, SQLite + outbox foundation, Cloud API + PostgreSQL shell | 01 (done) |
| 2 | 2 | First-run setup (offline/link), sign-in, business, branches, users, roles, devices, device enrolment and tokens | 02 (done, Z108 check open) |
| 3 | 3a | Catalog: products, categories, brands, units and conversions, barcodes, prices and price lists, tax categories, CSV import/export, price check by scan | 03 (done, Z108 check open) |
| 4 | 3b | Inventory: append-only stock ledger, balances, opening stock, receiving with a cost lot per delivery, adjustments (incl. damage/spoilage), **open-sack / repack conversion**, stock counts, low-stock list; seed units SACK, TRAY, DOZEN, BUNDLE, BOTTLE, CAN | 04 (done, Z108 check open) |
| 5 | 4a | POS checkout: cart by scan/search **and product tile grid with photos and category chips**, quantities and units (**kilo/decimal entry** from a sack), **quantity price breaks (auto-wholesale) and Wholesale-all mode**, discounts with approval, payments (cash, e-wallet/card reference) with quick tender buttons, receipt printing (`NOT AN INVOICE` until BIR registration), stock out on sale | 05 (accepted on PC, Z108 open) |
| 6 | 4a+ | **Customers and credit (utang)**: customers with credit limit, charge to account with downpayment, limit override by manager, partial payments, append-only customer ledger, statement of account, balances/aging, top debtors, balance on receipts | 05b (accepted on PC, Z108 open) |
| 7 | 4b | **BIR controls**: per-terminal invoice series, void and return series referencing the original, reprints marked `REPRINT`, non-resettable grand total, e-journal, special discounts (SC/PWD/solo parent/NAAC/MOV) rules engine, customers | 06 (accepted on PC, Z108 open) |
| 8 | 4c | Cash and day close: cash sessions, cash in/out, no-sale opens with approval, X- and Z-readings, Z-counter | 07 (accepted on PC, Z108 open) |
| 9 | 9a | Suppliers, purchase orders, receiving into stock, expenses; on-device reports (sales, stock, cash; owner dashboard: COGS, gross/net profit, inventory value, receivables, top products, top debtors, by payment method, top expenses, period filter) | 08 (first PC test passed Dec 13); 08b product setup, labels, Bluetooth printers (built Dec 13) |
| 9e | 4d | **Carinderia and restaurant (food service)**: order type, menu units, available/sold-out, add-ons, set meals; open orders, optional tables, kitchen tickets by station; bill-out, split bill, service charge, SC/PWD for groups; delivery channels and food reports (owner asked Dec 14, 2026) | 08e (approved Dec 14; Step 1 built, app 0.13.0) |
| 9f | 4e | **Modules, and fast food & café**: what a store sells is switched on per account and store; menu board, pay-first orders with a number, sizes, meals, ready list, recipes and ingredient stock (owner asked Dec 22, 2026) | 12 (built, app 0.24.0; owner test open) |
| 9g | 4f | **Stock transfers between stores**: send, slip, receive by count, differences, cancel; each device changes only its own stock and the server passes the records on (owner approved Dec 23, 2026) | 13 (built, app 0.25.0; owner test open) |
| 9h | 4g | **Computers and gadgets** (module): serial numbers and IMEIs, warranty claims and repairs as job orders, quotations and PC builds, reservations with deposits, installments owed by lenders, salesperson per item (owner approved Dec 23, 2026) | 14 (built, app 0.26.0; owner test open) |
| 9i | 4h | **One place per business**: each business has a screen with its selling, products, stock, reports and settings; products say which businesses use them (docs/SPRINT-15.md) | 15 (built, app 0.27.0; owner test open) |
| 10 | 5 | Offline hardening: **one-file encrypted backup, move to another device, restore as the same or a new terminal, import products into another business** (no internet), automatic daily backup; integrity checks, crash safety, upgrade tests for the APK and Windows installer | 09 (backup/restore/move built Dec 17, app 0.16.0) |

**Server track (after the offline app)**

| Order | Phase | Deliverable |
|---|---|---|
| 11 | 6 | Cloud API sync endpoints + PostgreSQL persistence (push processing, pull) |
| 12 | 7 | Automatic sync, multi-device and multi-store replication, stock transfers |
| 13 | 8 | Blazor monitoring portal and central management (products, prices, users across stores) |
| 14 | 10 | GitHub Actions releases + in-app updates |
| 15 | 9b | Accounting (double-entry) and payroll (versioned, configurable rules) |
| 16 | 11 | SaaS readiness: tenant admin, RLS, security and restore testing (billing only if the owner later wants it) |
| 17 | 12 | **BIR accreditation package** (pseudo-supplier): demo script, backend reports, e-journal/audit exports, documentation; PTU per terminal; then go-live |

Until Phase 6–7, each device keeps its own catalog and data. Several devices in one store share products by
CSV export/import (Sprint 03); everything they record is kept in the outbox and uploads once sync exists.
Invoice issuance to real customers starts only after Phase 12.

## 9. Acceptance tests before any real business uses it

Internet off → sales continue · app restarted offline → records remain · reconnect → pending sales
sync · same batch uploaded twice → one cloud sale · two devices sell at once → no duplicate IDs or receipt
numbers · transfer Store 1 → Store 2 → correct movements both sides · crash mid-checkout → no partial
sale · API down → local work continues · lost device → credentials revoked · backup restore works ·
invoice numbers gap-free after offline days and after DB restore · Z-reading reconciles with e-journal ·
SC/PWD discount computed and printed correctly · audit chain detects an edited record · encrypted DB file
unreadable when copied off the device · cross-tenant API access denied.
