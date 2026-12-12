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
│   │   ├── UniversalPOS.Infrastructure/          shared: sync engine core, HTTP client, resilience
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

| Phase | Deliverable |
|---|---|
| 1 | Solution, SQLite + outbox foundation, Cloud API + PostgreSQL shell (Sprint 01) |
| 2 | First-run setup (offline/link), login, business, branches, users, roles, devices, device enrolment and tokens (Sprint 02) |
| 3 | Products, barcodes, units, prices, stock ledger |
| 4 | POS checkout, payments, invoice printing, scanner, cash sessions, voids/returns, **BIR controls**: invoice series, grand total, X/Z readings, e-journal, special discounts, reprints, audit chain |
| 5 | Full offline hardening (crash safety, backup, integrity checks) |
| 6 | Cloud API sync endpoints + PostgreSQL persistence |
| 7 | Automatic sync, multi-device and multi-store replication, transfers |
| 8 | Blazor monitoring portal |
| 9 | Purchasing, expenses, accounting (double-entry), payroll (versioned, configurable rules) |
| 10 | GitHub Actions releases + in-app updates |
| 11 | SaaS readiness: subscriptions, tenant admin, RLS, security and restore testing |
| 12 | **BIR accreditation package** (pseudo-supplier): demo script, backend reports, e-journal/audit exports, documentation; PTU per terminal; then go-live |

Invoice issuance to real customers starts only after Phase 12. Phases 9–11 can run in parallel with the
accreditation process if the accredited scope is frozen first.

## 9. Acceptance tests before any real business uses it

Internet off → sales continue · app restarted offline → records remain · reconnect → pending sales
sync · same batch uploaded twice → one cloud sale · two devices sell at once → no duplicate IDs or receipt
numbers · transfer Store 1 → Store 2 → correct movements both sides · crash mid-checkout → no partial
sale · API down → local work continues · lost device → credentials revoked · backup restore works ·
invoice numbers gap-free after offline days and after DB restore · Z-reading reconciles with e-journal ·
SC/PWD discount computed and printed correctly · audit chain detects an edited record · encrypted DB file
unreadable when copied off the device · cross-tenant API access denied.
