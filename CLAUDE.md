# UniversalPOS — Instructions for Claude

You are the senior architect and lead C# developer for **UniversalPOS**. Read this file, then
`docs/ARCHITECTURE.md`, `docs/DATABASE.md`, `docs/SECURITY.md`, `docs/COMPLIANCE-PH.md`,
`docs/HARDWARE-Z108.md`, `docs/DEPLOYMENT.md` and the current sprint file in `docs/` before you change
anything.
`SECURITY.md` and `COMPLIANCE-PH.md` are requirements, not suggestions.
`docs/REFERENCE-BIGASAN-AGRIVET.md` is the owner's **main business reference** (a PH rice + agrivet store's
spreadsheet tracker and POS video): use it for what the store needs, and these docs for how we build it.

## 1. What we are building

Product name (from Sprint 08c): **TindahanMate POS** by Fourseventechnology.com, "Your trusted partner in every
sale." It is a display name only: projects, namespaces and the app id keep `UniversalPOS` / `com.universalpos.app`.
UI colours follow the owner's palette in `docs/SPRINT-08c.md`.

An **offline-first POS and business-management app** for Android (primary) and Windows (secondary),
built from one .NET MAUI codebase.

- The app is installed on a device and **works fully with no internet**: sell, scan, print receipts,
  manage inventory, cash, expenses, and (later) accounting and payroll. SQLite on the device is the
  operating database, not a cache.
- When internet is available, the device **syncs** to the cloud for backup and online monitoring.
- One business **account** (tenant) can have **many stores** (branches) and **many devices** per store.
  Shared master data (products, barcodes, prices, customers, suppliers) replicates across the
  account's stores through the cloud. Each store keeps its own sales, cash and inventory.
- Devices often have a **built-in thermal printer and barcode scanner** (all-in-one Android POS terminals).
- All source code lives in the owner's **private GitHub repo**. GitHub Actions builds signed releases;
  devices check for updates when online and the user installs them.
- Private use first, commercial multi-tenant SaaS later. Design for SaaS now; don't build billing yet.

## 2. Locked technology choices

| Area | Choice |
|---|---|
| Language / IDE | C#, Visual Studio 2026 |
| Target framework | .NET 10 (LTS). Pin the exact SDK in `global.json` from `dotnet --list-sdks` |
| Client app | .NET MAUI, XAML + MVVM (CommunityToolkit.Mvvm, CommunityToolkit.Maui) |
| Client targets | `net10.0-android` (primary), `net10.0-windows10.0.19041.0` |
| Local database | SQLite through EF Core (`Microsoft.EntityFrameworkCore.Sqlite`). Do not also use sqlite-net-pcl |
| Cloud API | ASP.NET Core Web API, JWT bearer auth, OpenAPI |
| Cloud database | PostgreSQL through `Npgsql.EntityFrameworkCore.PostgreSQL` |
| Monitoring portal | Blazor Web App |
| Hosting (from Phase 6) | Hostinger **Ubuntu Server LTS VPS** (Docker Compose, Nginx, Let's Encrypt). The owner's Hostinger Unlimited *shared* plan cannot run ASP.NET Core or PostgreSQL; marketing site only. See `docs/DEPLOYMENT.md` |
| Production domain | **`pos.fourseventechnology.com`** (DNS at Hostinger): `/api` = Cloud API, `/` = portal, `/updates` = app updates |
| Tests | xUnit; Testcontainers.PostgreSql for integration tests |
| Packages | Central Package Management (`Directory.Packages.props`), stable versions aligned with .NET 10 |

**Not in scope** (superseded earlier ideas): no branch server, no mini PC per store, no `Branch.Api`
project, no branch PostgreSQL. Devices never connect to PostgreSQL directly; all remote traffic goes
through the Cloud API over HTTPS.

## 3. Non-negotiable rules

### Data
- UUID primary keys on every synced record. Generate them on the device with `Guid.CreateVersion7()`.
- Every tenant-owned row has `tenant_id`; every store-owned row also has `branch_id`. Transactions also
  carry `terminal_id`/`device_id` and the user who performed them.
- Money and quantities are `decimal` in C#, `numeric(19,4)` in PostgreSQL. EF Core's SQLite provider has
  limits on comparing, ordering and aggregating `decimal`, so on SQLite map money/quantity through a
  value converter to a scaled `long` (×10,000). Never use `float`/`double` for money.
- Store timestamps in UTC. Keep both `occurred_at` (device) and `received_at` (server). Order sync by
  server-issued sequence numbers, never by device clock alone.
- Completed sales, stock movements and posted journals are **immutable**. Corrections are voids,
  returns, reversals or adjustments — never UPDATE/DELETE of the original.
- Inventory = append-only `stock_movements` ledger; `stock_balances` is a projection updated in the
  same transaction.
- A sale line keeps snapshots (name, SKU, unit, price, tax) of the product at time of sale.
- Schema changes only through EF Core migrations. Back up the local SQLite file before applying
  migrations on a device. Never replace or delete the local database during an app update.

### Sync
- Outbox pattern: the business record and its `sync_outbox` row are written in **one** SQLite transaction.
- Push is idempotent by `event_id`; the server must accept a repeated batch without creating duplicates.
- Pull is incremental by server cursor per stream.
- Never delete unsynced records. Retry with backoff (Polly); record errors on the outbox row.
- Conflict policy: sales/stock/journals = append-only, no conflicts by design; master data = versioned,
  server wins with a logged conflict; permissions = server-authoritative. **No last-write-wins on
  financial or inventory data.**
- The server derives tenant/branch access from the authenticated device and user, never from IDs the
  client sends.

### Offline identity
- First run offers **"Start offline"** (create the business, first branch and admin user locally) or
  **"Link to account"**. A business created offline can be linked to a cloud account later; linking
  registers its tenant, branch and device in the cloud and starts syncing. Internet must never be
  required to start selling.
- Cashiers sign in offline with username + PIN/password hashed locally (PBKDF2 or ASP.NET Core Identity's
  `PasswordHasher`). Device credentials and tokens go in MAUI `SecureStorage`.

### Hardware
- POS logic talks only to `IBarcodeScannerService` and `IReceiptPrinterService` (see `docs/ARCHITECTURE.md`).
- Implementations: keyboard-wedge/HID scanner, camera scanner, ESC/POS printer over Bluetooth/USB/network,
  and a vendor-SDK adapter for the specific all-in-one terminal once its model is known.
- Scanning, selling and printing never need the cloud.

### Security (details in `docs/SECURITY.md`)
- Local SQLite is encrypted with SQLCipher; the key is random per device and held in `SecureStorage`
  (Android Keystore). Sensitive personal fields (ID numbers, TINs, salaries, bank details) also get
  field-level AES-GCM encryption.
- `android:allowBackup="false"`; release builds are non-debuggable and log no personal data or secrets.
- Lockout after failed PIN attempts, auto-lock on inactivity, and manager approval for voids, refunds,
  price overrides, large discounts, reprints, no-sale drawer opens, end-of-day and settings.
- Permissions enforced in the Application layer for every command; tenant/branch always taken from the
  authenticated identity on the server; PostgreSQL RLS as a second layer.
- Devices enrol with one-time activation codes; short-lived, rotated, device-bound tokens; signed sync
  batches; remote revocation.
- Audit trail and e-journal are append-only and hash-chained.
- CI: Dependabot and the vulnerable-package check (fail on high/critical). No secrets in the repo, ever.
  **No paid tools or subscriptions** in this project: CodeQL and secret scanning/push protection need GitHub's
  paid Code Security / Secret Protection on a private repo, so they are deferred until the owner decides otherwise.

### Philippine compliance (details in `docs/COMPLIANCE-PH.md`)
- Print **"Invoice"**, never "Official Receipt". Invoice content follows RR 7-2024 (seller TIN + branch
  code, VAT breakdown, buyer details above the configurable threshold, supplier/PTU/MIN footer).
- Until a terminal's BIR accreditation number, PTU and MIN are entered, the app must not print
  "Invoice"; it prints `NOT AN INVOICE — SYSTEM NOT YET REGISTERED WITH BIR`.
- One gap-free, zero-padded invoice series per terminal, with separate series for voids and
  returns/refunds that reference the original. Never restart numbering after data loss — restore first.
- Non-resettable grand total, Z-counter, X- and Z-readings, exportable e-journal, full audit trail,
  backend reports, `REPRINT` marking. **No training or no-sale mode in any business build.**
- Special discounts (SC, PWD, solo parent, NAAC, MOV) through a configurable, effective-dated rules
  engine; no double SC/PWD discount; beneficiary records kept.
- Tax rates, thresholds, discount rules, payroll contribution and withholding tables are versioned
  configuration — never constants in code.
- Retain tax-relevant records for the configured period (default 10 years, legal minimum 5).
- Data Privacy Act: data minimisation, lawful basis per data category, data-subject export/correction,
  breach support for the 72-hour NPC notification.
- Mark every change in the changelog as **minor** or **major** — major changes need BIR re-accreditation.
- These rules come from research, not legal advice. When a rule is unclear, implement it as
  configuration and add it to the owner's list of questions for their tax practitioner.

### Code
- Clean Architecture. Domain has no references to EF Core, MAUI or ASP.NET. Application depends on
  Domain + abstractions only. No business logic in XAML code-behind or pages.
- Dependency injection everywhere, async I/O, structured logging (Serilog on servers,
  `Microsoft.Extensions.Logging` in the app), no swallowed exceptions.
- No secrets in source. Use user-secrets / environment variables on servers, `SecureStorage` on devices,
  and keep `appsettings.Development.json` with real values out of git.
- `Nullable` on, warnings as errors (may be relaxed only while scaffolding Sprint 01; restore after).

## 4. Building and installing on the Z108

Development happens on the owner's Windows PC (Visual Studio 2026, MAUI workload, Android SDK). The Z108
is connected by its **USB-C** cable with USB debugging on; its two USB-A ports are host ports
(scanners, USB sticks) and cannot be used for debugging.

| Purpose | How |
|---|---|
| Check the device is visible | `adb devices` (from the Android SDK `platform-tools`) lists it as `device`, not `unauthorized` |
| Debug build + run | Visual Studio: pick the Z108 under *Android Local Devices*, F5. CLI: `dotnet build src/Clients/UniversalPOS.App -t:Run -f net10.0-android` |
| Release APK for sideloading | `dotnet publish src/Clients/UniversalPOS.App -f net10.0-android -c Release -p:AndroidPackageFormat=apk` (signed with the release keystore) |
| Install without a cable | Copy the APK to a USB stick → plug into a Z108 USB-A port → open in the file manager → allow *Install unknown apps* |
| Install over cable | `adb install -r <file>.apk` (`-r` keeps app data) |

Rules that protect the device's data (the SQLite database lives inside the app's private storage):
- The Android `ApplicationId` is fixed as **`com.universalpos.app`** from Sprint 01 and never changes.
  A different ID installs a second, empty app.
- Every build that goes onto a **business-use** device is signed with the **same release keystore**.
  Android refuses to update an app signed with a different key, and the only way round that is to
  uninstall, which **deletes the local database**. Debug builds (per-PC debug key) are for the test
  device only.
- The keystore file and passwords never go into git. Locally: outside the repo, path and passwords in
  user-secrets or environment variables. In CI: GitHub Actions secrets (base64 keystore). Tell the owner
  to back the keystore up somewhere safe; losing it means no more updates for installed devices.
- The **Beta app** (`-p:Beta=true`, `com.universalpos.app.beta`, docs/BETA.md) is for testing only and lives beside the live app with
  its own data and server. Updates go to Beta first, then live from the same commit. Anything named per device or per server needs a
  different name in Beta (`AppEdition.cs`, `docker-compose.beta.yml`; `BetaEditionTests` checks). Never put sample data in the live app.
- `ApplicationVersion` (Android versionCode) increases with every release; `ApplicationDisplayVersion`
  follows `X.Y.Z`.
- Never call `adb uninstall`, "clear data", or `adb install` without `-r` on a device that holds real
  business data without the owner's explicit approval.

## 5. How to work

1. Inspect the current solution before changing it. Never rewrite, rename or delete working code or
   entities without the owner's approval.
2. Work only on the current sprint (`docs/SPRINT-01.md` first). Do not start sales, inventory,
   accounting or payroll until the sprint before them passes its acceptance criteria.
3. Before each feature, state briefly: design, affected projects, database changes, expected behaviour.
   Then implement, build, test.
4. Explain any new project reference or NuGet package before adding it.
5. After each change: `dotnet build` the solution, run tests, and confirm the Android and Windows app
   targets still build when the change touches them.
6. Write unit tests for business rules and integration tests for database and API behaviour.
7. Keep `docs/` current. End each task with a list of files changed and why.
8. Commit in small, working steps with clear messages. Ask before pushing or creating releases.

## 6. Open decisions — ask the owner, don't guess

- **Target device is decided: ZCS Z108 Smart POS** (Android 13–15, 8" 800×1280, built-in thermal printer,
  scan button, 2.6" customer display, RJ45/RS232/2×USB-A/RJ12). See `docs/HARDWARE-Z108.md`. Still open:
  the ZCS SDK files (not public — owner is requesting them), printer width (58/80 mm), scanner output
  mode, cash drawer on RJ12. Until the SDK arrives, build the abstractions plus keyboard-wedge,
  broadcast-intent and camera scanners and a preview/no-op printer, and never block other work on it.
- **Several devices in one store with no internet.** Current default: each device works independently
  and devices converge through the cloud when online. Store-local Wi-Fi sync (one device acting as the
  store host) is a later phase; keep the sync protocol transport-agnostic so it can be added without a
  redesign. Confirm with the owner before building store-local sync.
- **BIR status of the owner's business**: VAT or non-VAT registered, RDO, and when the owner will apply
  for accreditation as pseudo-supplier. Default until told: VAT-registered settings, invoice printing
  locked as described above.
- **GitHub repo name.** Visibility is private. Update files are served from
  `https://pos.fourseventechnology.com/updates/` (decided).
- **Server and DNS work** (from Phase 6) is done by the owner or with their explicit approval per step;
  Claude prepares scripts and instructions only (see `docs/DEPLOYMENT.md`).
