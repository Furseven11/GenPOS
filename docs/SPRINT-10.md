# Sprint 10 — Server: sync, cloud API and monitoring portal (DRAFT, for the owner's approval)

Status: **draft, not approved, nothing built.** Written Dec 21, 2026 after the offline app track was finished
(Sprints 01–09, carinderia 08e Steps 1–4 and the separate Carinderia till, app 0.20.1). This is the owner's step 4
of Dec 20: plan the server for central monitoring and sync, and get approval before building.

This sprint covers roadmap phases 6, 7 and 8 (`docs/ARCHITECTURE.md` §8). It is built in **four steps**, the same way
as the carinderia: the owner tests each step on the PC before the next one starts.

## 1. What the owner gets

- **Every device uploads its records automatically** when it has internet: sales, voids and returns, stock
  movements, utang, cash and X/Z-readings, expenses, purchase orders, e-wallet services, carinderia orders. Selling
  never waits for the internet; a device that is offline for days uploads everything when it comes back.
- **A web portal** at `https://pos.fourseventechnology.com/` (phone or PC browser) where the owner signs in and sees
  all stores and devices at once: today's sales by store and terminal, cash and Z-readings, low stock, top items,
  utang totals, expenses, carinderia sales, and when each device last synced.
- **Central management**: products, prices, categories and users can be edited once in the portal and reach every
  device of the account. Several devices in one store finally share one product list without CSV files.
- **Safer recovery**: the invoice series, grand total and Z-counter of every terminal are also kept in the cloud, so
  a broken device can be restored from the cloud as well as from the one-file backup.
- **Device control**: the portal lists every device (app version, last sync, status) and can block a lost or stolen
  device. Activation codes for new devices are made in the portal.

What does **not** change: the device's SQLite database stays the real working database, invoices and readings are
still made on the device, and the app works fully offline.

## 2. The four steps

### Step 1 — Upload (sync push) and a local cloud on the PC (app 0.21.0)

- **Local cloud for development and testing**: `deployment/cloud/docker-compose.yml` runs PostgreSQL, the Cloud API and
  the portal on the office PC with Docker Desktop (already installed, free). No hosting is needed for Steps 1–3.
- **Link to account** (built in Sprint 02) is finished end to end against the local cloud: the device enrols with an
  activation code and gets its device-bound tokens.
- **Automatic upload**: a background sync service on the device reads `sync_outbox` in order and pushes batches to
  `POST /api/sync/push` with retry and back-off (Polly). Each row records its attempts and last error. Nothing is
  ever deleted before the server confirms it. Rows are marked sent only after the server's acknowledgement.
- **First upload of an existing business**: a device that has been working offline uploads its whole history from its
  first record (default; see question 6).
- **Server processing**: the inbox (already built: idempotent by `event_id`) gets a processor that turns each event
  into cloud tables: one per record type, keyed by the device's UUIDs, with `tenant_id` and `branch_id` taken from
  the device token, never from the payload. A repeated batch creates no duplicates. An event the server can't
  process is parked with its error and shown in the portal; it never blocks the events behind it.
- **Signed batches**: each batch is signed with the device's key (made at enrolment) and the server checks the
  signature (the TODO in `SyncController`).
- **Sync status on the device**: Settings › Sync shows pending items, last success and the last error; the header shows
  a small "not synced for N hours" warning after a configurable time (default 24 h).

### Step 2 — Monitoring portal (read-only)

- Blazor portal (`UniversalPOS.Admin`, already in the solution as an empty shell) with **owner sign-in**: email and
  password, plus **two-step sign-in with a free authenticator app** (TOTP: Google Authenticator, Microsoft
  Authenticator, Aegis). Lockout after failed attempts. Cookies `Secure; HttpOnly; SameSite=Strict`.
- **Dashboard**: today / this week / this month by store and by terminal: sales, voids and returns, discounts
  (SC/PWD), payment methods, gross profit (Owner/Admin only, same rule as the device), expenses.
- **Lists and reports**: sales with drill-down to the receipt, X/Z-readings per terminal, stock on hand and low stock
  per store, utang balances and aging, supplier payables, e-wallet services, carinderia reports (order type,
  delivery channels and commissions).
- **Devices**: every device with app version, last sync, pending count and parked errors; **block device** (the
  device stops syncing and drops to read-only at its next contact) and **make activation code**.
- Monthly sales CSV export across stores (same columns as the device export).

### Step 3 — Download (sync pull) and central management (app 0.22.0)

- `GET /api/sync/pull?stream=…&after=…` with server cursors per stream. Streams: catalog (products, units, barcodes,
  categories, brands, prices and price lists), customers, suppliers, users and roles, settings, food menu settings.
- **Master data is versioned**: each record carries a version. If a device and the portal both change the same product
  while offline, **the server wins** and the losing change is kept in a conflict log the owner can see (CLAUDE.md
  rule; no last-write-wins on money or stock, which never conflict because they are append-only).
- **Portal editing**: products and prices (all stores or one store), categories, users, roles and store access, PIN
  reset. Every change is audited with who and when.
- **Several devices, one store**: each device keeps its own sales, series and cash; products and customers converge
  through the cloud. Stock per store comes from all of that store's devices.
- **Restore from cloud**: on a new device, "Link to account" can bring back a terminal's series, grand total and
  Z-counter (with the same safety rules as the one-file restore in Sprint 09), plus the store's products and customers.

### Step 4 — Going live on a real server (owner approves each step)

- Scripts and instructions only (CLAUDE.md and `docs/DEPLOYMENT.md` rules: Claude never logs into the server, DNS or
  Hostinger): server hardening, Docker Compose, Nginx with free Let's Encrypt certificates, nightly encrypted
  PostgreSQL backup to a second place, and a **restore test** before any real data goes up.
- The `/updates` folder moves from the shared hosting to the server; the app does not change.
- Where the server runs is **question 1** below.

## 3. Security (SECURITY.md applies in full)

- All traffic over HTTPS; release builds refuse plain HTTP.
- Tenant and branch always come from the authenticated device or portal user, never from IDs in the request.
- PostgreSQL row-level security as a second wall between accounts; the app uses a database role without DDL rights.
- Device tokens short-lived and rotated (already built); signed batches; rate limits on every endpoint.
- Personal data fields stay encrypted with AES-GCM in the cloud too (SC/PWD IDs, TINs); the portal shows them masked.
- Append-only audit trail in the cloud for portal sign-ins, edits, blocks and exports.
- No secrets in the repo: server secrets in a `.env` file on the server (mode 600), only `.env.example` in git.

## 4. Changes to the database and projects

- **Device (SQLite)**: `sync_outbox` gains attempt count, next try time, last error and sent time (one migration);
  a `sync_state` table for pull cursors and conflict notes; master-data rows gain a `version` column (Step 3).
- **Cloud (PostgreSQL)**: one table per synced record type (sales, sale lines, payments, stock movements and balances,
  customer ledger, cash movements, readings, expenses, purchase orders, services, open orders), devices and their
  public keys, portal users with MFA secrets, audit log, conflict log, parked events. EF Core migrations in
  `UniversalPOS.Infrastructure.Postgres`; integration tests with Testcontainers (free).
- **No new paid service.** Likely new free packages (each explained before it is added): Polly is already planned;
  a TOTP library for portal MFA (or ASP.NET Core Identity's built-in authenticator support, preferred).

## 5. Owner's questions (defaults in bold)

1. **Hosting.** The server must run somewhere that is on 24/7. The CLAUDE.md plan is a Hostinger VPS, which is a
   **monthly paid plan** (a few US dollars a month for the smallest 4 GB plan; check the current price), and the
   project rule is "no purchases or subscriptions". Options: (a) **build and test Steps 1–3 on the office PC with
   Docker for free, and decide hosting before Step 4**; (b) a Hostinger VPS (paid); (c) a free cloud tier such as
   Oracle Cloud Always Free (no monthly fee, but sign-up asks for a card for identity checks and free limits can
   change); (d) the office PC as the server (free, but only works while that PC and its internet are on).
2. **Who signs in to the portal at first?** **Owner only (Owner/Admin roles)**; store managers later.
3. **Sync timing.** **Every 2 minutes while online, and right after a Z-reading**, on Wi-Fi or mobile data.
4. **Product photos.** **Not synced in this sprint** (they are large); each device keeps its own photos.
5. **Editing products in two places.** **Server wins, with a conflict log**; devices can still add and edit products
   offline.
6. **Existing offline businesses.** **Upload the full history** from the device's first record when it is linked.
7. **Licensing for subscribers** (activation codes per plan, device limit, offline licence, updates only for activated
   devices; saved plan from Dec 14). **Separate sprint after this one**; Step 2 only adds the device list, block and
   activation codes.
8. **CI building the signed APK and Windows setup** with the keystore as a GitHub secret. **Later**, with releases
   (phase 10); manual builds continue.

## 6. Acceptance (each step tested on the PC)

- Step 1: two devices (PC + phone, or two PC databases) linked to the local cloud; sell offline, reconnect, all
  records arrive once; pushing the same batch twice adds nothing; a bad event is parked and the rest go through.
- Step 2: portal sign-in with authenticator code; dashboard numbers match each device's reports for the same day;
  blocking a device stops its sync.
- Step 3: change a price in the portal, it reaches both devices; edit the same product on a device and in the portal
  while offline, the portal wins and the conflict shows; restore a terminal from the cloud on a fresh install.
- Step 4: server live with HTTPS, backup and a successful restore test recorded in `docs/ops/restore-log.md`.
