# Sprint 10 — Server: sync, cloud API and monitoring portal (DRAFT, for the owner's approval)

Status: **draft, not approved, nothing built.** Written Dec 21, 2026 after the offline app track was finished
(Sprints 01–09, carinderia 08e Steps 1–4 and the separate Carinderia till, app 0.20.1). This is the owner's step 4
of Dec 20: plan the server for central monitoring and sync, and get approval before building.

**Revised Dec 21:** the owner chose to run the server on **their own always-on Ubuntu server** (LAN address
192.168.1.78, Docker already running other containers) instead of a paid VPS. §3 covers that server: outside access,
its own Linux user `fursevenpos` with rootless Docker so it and `kwatroserv` can't see each other, behind the existing
Caddy, memory limits next to the AI services, NAS backups and UPS. No monthly
hosting fee.

This sprint covers roadmap phases 6, 7 and 8 (`docs/ARCHITECTURE.md` §8). It is built in **four steps**, the same way
as the carinderia: the owner tests each step on the PC before the next one starts.

## 1. What the owner gets

- **Every device uploads its records automatically** when it has internet: sales, voids and returns, stock
  movements, utang, cash and X/Z-readings, expenses, purchase orders, e-wallet services, carinderia orders. Selling
  never waits for the internet; a device that is offline for days uploads everything when it comes back.
- **A web portal** at `https://pos.fourseventechnology.com/` (phone or PC browser, from anywhere) where the owner signs in and sees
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

### Step 1 — Upload (sync push) and the server on the Ubuntu box, LAN only (app 0.21.0)

- **Server on the owner's Ubuntu server**: `deployment/cloud/docker-compose.yml` runs PostgreSQL, the Cloud API and the
  portal under their own Linux user `fursevenpos` with rootless Docker and memory limits, invisible to `kwatroserv` (§3.1). In Steps 1–3
  it is reached only on the LAN at `http://192.168.1.78:5082` by Debug builds (CLAUDE.md allows plain HTTP only in Debug and only
  to the configured dev host). Nothing is open to the internet yet.
- **Installing and updating**: `git clone` of the public repo on the server and `docker compose up -d --build`, from a
  script run as `fursevenpos`. No secrets in the repo; server secrets in `/srv/tindahanmate/.env` (mode 600).
- **Link to account** (built in Sprint 02) is finished end to end against the Ubuntu server: the device enrols with an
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
- **Sync status on the device**: Settings › Sync shows pending items, last success and the last error; the Home screen
  shows a "Not synced with the cloud" warning after a configurable time (default 24 h).

#### Step 1 as built (Dec 21, app 0.21.0 (22))

- Device: `SyncPushService` (Application) uploads up to 20 batches of 100 per run; `SyncCenter` (App) runs it 15 s
  after start, every 2 minutes, on network change and after a Z-reading. Back-off 30 s doubling to 30 min per row
  (`sync_outbox.next_attempt_at`), order kept. Signature: ECDSA P-256 over `upos-push-v1\n` + SHA-256 of the body,
  header `X-Upos-Signature`.
- Server: `SyncController` checks the signature before reading the batch; `SyncInboxProcessor` (background, every 5 s)
  fills `reporting.sales` and marks voids; other event types are stored and marked processed until Steps 2–3 need them.
- Server setup: `deployment/cloud/README.md` (scripts `01-create-pos-user.sh`, `02-lan-firewall.sh`,
  `03-hide-processes.sh` optional, `install.sh`, `tm-admin.sh`). Image and compose stack were built and started in a
  test (health OK, migrations applied, about 70 MB API and 45 MB database at idle).
- Admin account (question 10): **answered Dec 22: the owner made a separate admin account `posadmin`** for sudo work
  (key-only SSH). Office has two subnets: PCs and NAS on 192.168.0.0/24, server on 192.168.1.0/24; 5082/5083 open to both.

#### Step 1 test on the PC and the server

1. Server: follow `deployment/cloud/README.md` (setup scripts, `install.sh 192.168.1.78`); from the PC,
   `http://192.168.1.78:5082/api/health` says healthy. As `kwatroserv`, `ls /srv/tindahanmate` is refused and
   `sudo docker ps` does not list `tm-api` / `tm-postgres`.
2. PC: `appsettings.local.json` with `"ApiBaseUrl": "http://192.168.1.78:5082/"`, Debug build. Make a link code with
   `tm-admin.sh activation-code create --kind link-business`, then Settings › Cloud account › Link.
3. Settings › Sync with the cloud: within 2 minutes "Nothing waiting to upload"; `tm-admin.sh sync status` shows the
   device with its records done and 0 parked.
4. Unplug the network (or stop the server: `docker compose … stop tm-api`), sell 3 items: the Sync screen shows them
   waiting and the last problem. Reconnect: they upload by themselves; `sync status` count rises by exactly those records.
5. Set the warning to 6 hours, keep the server stopped: the Home warning appears once records wait longer (or check
   that it does not appear while everything is uploaded).
6. Take a Z-reading: the Sync screen shows a fresh upload right after it.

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

#### Step 2 part A as built (Dec 22, server only; no app change)

Owner approved starting Step 2 before the Step 1 test (Dec 22). Design direction: `src/Clients/UniversalPOS.Admin/DESIGN.md`
(owner's app palette, Inter, navy sidebar; tokens in `wwwroot/css/tokens.css`).

- **Portal** (`UniversalPOS.Admin`, Blazor static server rendering: no live connection, plain forms, works on phone and PC):
  Dashboard (today / yesterday / this week / this month; all stores or one: net sales, sales count and average,
  discounts, voids; net sales by hour or day; by store; by device; "needs attention": devices not uploading for 24 h,
  never uploaded, records set aside), Sales list (newest 500 of the period), Devices (app version, last upload,
  received, set aside, status; **Block** with reason; **Add a device to a store** makes a one-time join code), Set-aside
  records with **Try them again**.
- **Sign-in**: ASP.NET Core Identity (new package `Microsoft.AspNetCore.Identity.EntityFrameworkCore`, free, Microsoft).
  Users are made on the server only (`tm-admin.sh portal-user create`), temporary password shown once; first sign-in forces
  a new password (12+ characters) and an authenticator app (TOTP, QR drawn on the server). Every page except sign-in needs
  the code (`amr=mfa`). Lockout 5 tries / 15 min. Cookies HttpOnly, SameSite=Strict, Secure (plain HTTP allowed only
  while `Portal:RequireHttps=false` on the LAN). Authenticator secrets are stored encrypted (Data Protection keys on the
  `tm-portal-keys` volume). Strict Content-Security-Policy, no framing.
- **Scope**: every query takes the business from the signed-in user; store and device ids from the address are checked
  against it. Blocking and codes reuse the Step 1 handlers. **Audit**: `portal.audit_log`, append-only, hash-chained
  (sign-ins, failures, lockouts, setup, blocks, codes, retries, user create/reset).
- **Server**: `tm-portal` container (512 MB cap, read-only), LAN port 5083; `02-lan-firewall.sh` opens 5082 and 5083.
- Tests: `tests/UniversalPOS.Portal.Tests` (15: sign-in required on every page, business isolation, voids left out, block
  and codes only for own devices/stores, audit chain, encrypted secret, Manila periods, safe return address).

**Sign in with Google (added Dec 22, owner's request).** Optional, off until `PORTAL_GOOGLE_CLIENT_ID/SECRET` are in the
server `.env`. Only for an existing owner account that finished setup; matched by the Google-verified email the first
time, then by the linked Google account. The authenticator code is always asked after Google (2FA). Google refuses
LAN IP return addresses, so it works from Step 4 (HTTPS domain) or through an SSH tunnel to `http://localhost:5083`.
Step 4 must pass the original `https` scheme to the portal (forwarded headers from the tunnel/Caddy), or Google
will reject the `http://` return address. Tests: `PortalGoogleTests`.

#### Step 2 part B as built (Dec 22, server only; no app change)

- **Filed on the server** (`SyncInboxProcessor` → `ICloudInboxProcessing`, migration `S10_PortalReports`, schema
  `reporting`): sale tax columns, cost, customer, delivery channel, commission and guests; payments; returns; every
  stock movement (sale, void, return, stock documents); reorder levels; products, units, categories, customers and
  suppliers (highest `row_version` wins, never moved to another business); customer and supplier ledger lines;
  e-wallet/load/bills services and their voids; expenses and their voids; Z-readings. Every write is idempotent
  (`ON CONFLICT DO NOTHING`, set-once voids), so a record can be filed again safely.
- **Existing uploads are filed too**: the migration puts already-processed records of these types back in line, so
  the history the devices uploaded in Step 1 shows up without a new upload.
- **Portal**: dashboard adds gross profit, expenses and payment methods. New **Reports** page with tabs: Profit &
  payments (sales less VAT, cost, returns, delivery commission, expenses), Z-readings, Stock (on hand and low stock),
  Utang and Payables (balances, aged oldest-first: not yet due, 1–30, 31–60, over 60 days), E-wallet & bills,
  Expenses by category, Carinderia (order types and delivery channels). Each tab has the period and store chips.
- **Monthly file for the accountant**: `Reports › Profit & payments › Download CSV` (`/reports/monthly.csv?month=YYYY-MM`),
  one row per store and local day with Gross, Regular and Special discounts, VAT exemptions, Vatable, VAT, VAT-exempt,
  Zero-rated, Total, Voids, Returns, Net. UTF-8 with BOM for Excel; text cells cannot start a formula.
- Not uploaded by the devices, so not on the portal: X-readings (printed only) and the full Z-reading breakdown (the
  Z event carries counter, grand totals and net; the rest stays on the device).
- Tests: `PortalReportsTests` (portal), `SyncPushTests.Portal_report_records_are_filed_once…` (API), and the
  device-to-cloud test now checks that real device payloads land in `reporting.units`.

#### Step 2 part B test (on the office server)

1. Update the server (`install.sh` as `fursevenpos`). The migration runs on start and files the earlier uploads.
2. Portal › Reports: compare with the app's own reports for the same day: profit and payment methods, stock on hand
   for two products, a customer's utang balance, e-wallet totals, expenses, the last Z-reading.
3. Download this month's CSV and open it in Excel; compare a day's totals with the device's monthly export.

#### Step 2 test (PC or phone on the office Wi-Fi)

1. Update the server (`install.sh` as `fursevenpos`) and run `sudo bash 02-lan-firewall.sh 192.168.0.0/24 192.168.1.0/24` again (adds 5083).
2. `tm-admin.sh device list` → business code; `tm-admin.sh portal-user create --tenant <CODE> --email <you> --name "<you>"`.
3. Open `http://192.168.1.78:5083`, sign in with the temporary password, set your password, scan the QR, type the code.
4. Dashboard: today's net sales and count match the device's own report for today (Reports › Sales); try This week and
   each store.
5. Sign out and in again: password, then the 6-digit code. Five wrong codes lock the account for 15 minutes.
6. Devices: make a code for a store and link a second device (or a second PC database) with it; it appears in the list
   and starts uploading. Block it: its next sync is refused and the Sync screen on it shows the problem.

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

#### Step 3a as built (Dec 22, app 0.22.0 (24))

- **Server master store** (migration `S10_MasterPull`): `sync.master_records` holds one copy of every unit, category,
  brand, price list, product and price of the business (payload in the devices' own shape, version, sequence number
  from `sync.master_seq`). Filed from the devices' uploads by the inbox processor, each inbox event once
  (`sync.master_filed_events`): a higher version replaces the server copy; the same content changes nothing; anything
  else is a **conflict the server wins**: its copy stays, its version is lifted above the device's so every device takes
  it, and the device's payload goes to `sync.master_conflicts` (append-only). Prices are append-only (version 1).
  The migration files the catalog records already uploaded.
- **Download** `GET /api/sync/pull?after=<cursor>&max=500` (device token, active devices only, business from the token).
- **Device**: after a clean upload the Sync run downloads pages and applies them (`MasterDataApplier`, server wins, no
  outbox rows so nothing comes back up). A page is one transaction with the new cursor (`sync.pull_cursor`); if it fails,
  the page is redone record by record. Records that must wait (a unit, category or brand not here yet; a SKU or barcode
  already used by another product on this device) are kept in `sync.pull_problems`, shown on the Sync screen and tried
  again at the end of each run. Photos are not synced; a product's base unit never changes.
- **Portal › Products**: search, edit name, receipt name, category, on sale/hidden, and prices per unit for all stores
  or one store (an empty store price means "use the all-stores price"). Saving checks the version the page was opened
  with, writes a new version (and new price records from now on), and is audited (`product.edited`).
- Not in 3a: adding products on the portal, barcodes/units on the portal, customers/suppliers, cashiers and roles, PIN
  reset, restore from cloud (Step 3b).
- Tests: `SyncPullPersistenceTests` (device, real SQLite), `SyncPushTests.Master_data_is_handed_out…` (conflict,
  isolation, auth), `DeviceToCloudTests.A_product_made_on_one_device_reaches_the_other…`, `PortalCatalogTests`.

#### Step 3a test (office server + two PCs or a PC and a phone)

1. Update the server (`install.sh`), rebuild the app (0.22.0) on the PC.
2. Sync the PC, then on the portal open Products, change a price for all stores and the name of one product, save.
3. On the PC press Sync now (or wait 2 minutes): the till shows the new name and price; the Sync screen says what was
   downloaded.
4. Optional: join a second device to the store with a portal code; after its first sync it has the PC's products.

#### Step 3b as built (Dec 22, same app 0.22.0)

- **More downloads**: customers, suppliers, stores, roles and users are filed in the master store too (migration
  `S10_MasterPeople` files the ones already uploaded) and every device downloads them. A supplier's TIN is encrypted
  with each device's own key, so it is not copied to other devices. A customer, supplier, store, role or username whose
  code is already used by a different record on a device waits on that device with its reason.
- **System roles**: every device seeds its own Owner, Admin, Manager and Cashier roles. The server keeps the first one
  filed per code and remembers the other devices' ids of the same role (`sync.master_aliases`); users are filed with the
  server's role ids. A device maps the server's system roles to its own by code (app setting `sync.role_aliases`). A
  device's change to a system role it shares with others counts as a lost edit when it differs (server wins).
- **PINs stay on the devices (owner's coordinator choice, Dec 22: "PIN set once on each device")**: no PIN or password
  hash is uploaded. A user made on another device arrives without a PIN; a manager sets it once on each device (Settings ›
  Users › reset PIN). The portal's **PIN reset** makes the PIN stop working on every device (`pinResetId` in the user's
  record; each device does it once, app setting `sync.pin_resets`). Sharing PINs across devices, encrypted with a
  business key the server never sees, can be added later without changing this.
- **Safety**: a downloaded change that would leave a device without an active owner who has a password waits instead.
  The portal refuses to disable or demote the only active owner.
- **Portal › Staff**: list of people and roles; edit a person's name, whether they can sign in, store access, a role for
  all stores and/or an extra role per store, and PIN reset; edit a role's permissions (not the Owner role). **Lost edits**
  (`/changes`) lists the newest 100 device changes that lost against the server's copy. Every save is audited
  (`user.edited`, `user.pin_reset`, `role.edited`).
- Not built: adding users on the portal (added on a device), restore from cloud (Step 3c).
- Tests: `SyncPullPersistenceTests` (customers/suppliers, PIN reset and last-owner guard), `DeviceToCloudTests` (a cashier
  made on counter 1 arrives on counter 2 with counter 2's own role; the server keeps one role per code), `PortalPeopleTests`.

#### Step 3b test

1. Update the server and rebuild the PC app.
2. Portal › Staff: the people and roles from the PC are listed. Change a cashier's name and tick **Reset the PIN**, save.
3. On the PC press Sync now: the cashier's new name shows, and their old PIN no longer works. As the owner, open
   Settings › Users and set a new PIN for them; they sign in with it.
4. Portal › Staff › a role (for example Cashier): untick one permission, save, sync the PC, and check the cashier can't do
   that any more.

#### Step 3b extras (owner asked Dec 22)

- **Add a person on the portal** (Staff › *Add a person*, `/staff/new`): username, name, stores and roles (not Owner). The
  person is filed as a new `user` master record (origin portal, audit `user.added`) and reaches every device of the
  business on its next download, without a PIN or password; a manager sets them on each device (Settings › Users). A
  username already used in the business is refused. This is a till sign-in only, not a portal account.
- **Reset a password on the portal** (Staff › Edit › *Reset the password*): like the PIN reset, it sets `passwordResetId`;
  each device removes that person's password once (`User.ClearPassword`, ids kept in `sync.pin_resets`) and a manager sets
  a new one there. The only active owner's password can't be reset from the portal (it is changed on a device), and a
  device keeps the change waiting if it would leave it with no owner who has a password.
- Tests: `PortalPeopleTests.Owner_adds_a_cashier_and_resets_a_password…`, `SyncPullPersistenceTests` (password reset).

#### Step 3c as built (Dec 22, same app 0.22.0)

- **Numbers to the cloud**: before each upload a device queues a snapshot of its last number per series (invoice, void,
  return, Z-counter, shift, cash slip) and its accumulated totals (grand total, gross, discounts, VAT, voids, returns,
  counts) when they changed (event `compliance.terminal_state`, app setting `sync.terminal_state_sent`). The server keeps
  the newest per device (`sync.terminal_states`, migration `S10_TerminalRestore`); a device only reports itself.
- **Continue an old counter** (Settings › Sync, Owner/Admin, permission `backup.restore`): a new counter of the store lists
  the store's other counters with their last uploaded numbers, and continues one. Rules (server and device): the old
  counter must be **blocked on the portal first** (Devices), so two counters never use the same numbers; each old counter
  is continued **once** and each new counter continues at most one (`sync.counter_continuations`); the new counter must
  not have issued any number and has no open shift. The device then moves each series forward to the old counter's last
  number, starts its grand total and other totals from the old ones (`TerminalTotalBalance.CarryOver`), writes a
  `CONTINUE` e-journal entry (where each series continues, and that numbers printed after the last upload are not known)
  and audits `terminal.continued`. The first Z on the new counter starts from the carried grand total.
- Products, customers, users and prices come with the normal download. Sales history, stock, cash and the old e-journal
  stay in the cloud reports; they are not copied back (use the one-file backup of Sprint 09 for a full restore).
- The BIR registration is not carried over (see COMPLIANCE-PH.md, new questions for the tax practitioner).
- Endpoints: `GET /api/sync/counters`, `POST /api/sync/counters/{id}/continue` (device token, active devices only; store
  from the token; 409 with the reason when a rule says no; asking again after a failure returns the same numbers).
- Tests: `DeviceToCloudTests.A_replacement_counter_continues…` (two sales on counter 1, refused while counter 1 is active,
  continued after blocking it, the next sale on counter 2 is number 3 and the grand total goes on), domain test for
  `CarryOver`.

#### Step 3c test

1. Update the server, rebuild the PC app, make one or two test sales and press Sync now.
2. Set up a second counter (another PC or a phone) and join the same store with a code from the portal (Devices).
3. On the portal, block the first counter (Devices › Block).
4. On the second counter: Settings › Sync › *Continue an old counter's numbers*, pick the first counter, confirm. Its next
   sale continues the first counter's receipt number, and a Z-reading shows the carried grand total.

### Step 4 — Open it to the stores over the internet (owner approves each step)

- Scripts and instructions only (CLAUDE.md and `docs/DEPLOYMENT.md` rules: Claude never logs into the server, the
  router, DNS, Cloudflare or Hostinger; the owner runs or approves each command).
- `https://pos.fourseventechnology.com` through the **existing Caddy** (one new site block), reached from outside by
  port forwarding or Cloudflare Tunnel (§3.2). Release builds switch to that HTTPS address.
- Nightly encrypted backups to the NAS and a **restore test** recorded in `docs/ops/restore-log.md` before real store
  data goes up (§3.3). UPS with automatic safe shutdown (§3.4).
- The `/updates` folder moves from the shared hosting to the Ubuntu server (same URL); the app does not change.

#### Step 4 as built (Dec 22, server only, no app change)

- **Own front, no shared Caddy change**: option B (Cloudflare Tunnel, owner's choice). Two services in the POS's own
  compose, started only when `CLOUDFLARE_TUNNEL_TOKEN` is in `.env` (profile `internet`): `tm-edge` (Caddy 2.11, its own
  Caddyfile `deployment/cloud/edge/Caddyfile`: `/api/*` → tm-api, `/updates/*` → files in `/srv/tindahanmate/updates`
  read-only, the rest → tm-portal; body limits; no admin API; no published port; fixed address 172.30.10.250) and
  `tm-tunnel` (cloudflared 2026.12.2, connects out). Nothing opened on the router or the server; the other projects'
  Caddy and containers are untouched, and the POS user still can't see them.
- **Real client address and https**: the API and portal read `X-Forwarded-For`/`-Proto` only from tm-edge's address
  (`Proxy__Trusted`, `ProxyHeaders.cs`); tm-edge fills them from Cloudflare's `CF-Connecting-IP`. A LAN client on the
  direct ports can't fake them. Rate limits and sign-in lockouts see the real address; cookies are Secure with
  `PORTAL_REQUIRE_HTTPS=true`.
- **Offsite copy**: `tm-backup.sh offsite` (rclone, already-encrypted file, keeps 8), weekly timer
  `tm-backup-offsite` (Sun 04:15) when `TM_OFFSITE` is set.
- **Backup warnings on the portal**: tm-backup.sh writes its results (no secrets) to `/srv/tindahanmate/status/backup.txt`;
  the dashboard's *Needs attention* says when no backup finished, the nightly one is late (>30 h) or failed, or the
  offsite copy failed or is late (>8 days), and shows the newest backup time (`BackupStatusReader`).
- **UPS**: `scripts/05-ups-nut.sh` (NUT standalone, usbhid-ups, shutdown on low battery; keeps an existing NUT setup
  unless `--replace`; `--test` only reads the UPS).
- **Owner's steps**: `deployment/cloud/STEP-4-INTERNET.md` (save the update files to the server first, move DNS to
  Cloudflare keeping every record DNS-only, create the tunnel with public hostname `pos` → `http://tm-edge:8080`, turn it
  on, checks, optional Cloudflare Access with bypass for `/api` and `/updates`, offsite, UPS, before-real-data list).
- Tests: `BackupStatusTests`; the edge Caddyfile was run in Docker (routes, headers, update file served).

## 3. The Ubuntu server (owner's own, always on)

Survey of Dec 21 (read-only): **Ubuntu 26.04.1 LTS**, 4 CPU cores, 15 GB RAM of which about 9 GB is used by the
owner's AI services (Ollama about 5.4 GB, a speech service about 3.8 GB), so **about 6 GB is free**; 4 GB swap. NVMe
disk with 845 GB free. A **14 TB NAS** (7.5 TB free) is mounted at `/mnt/nas`. Wired LAN 192.168.1.78 behind the
router. Docker is installed with other projects on 172.17–172.20.x networks. **Caddy** already owns ports 80 and 443
(admin on 127.0.0.1:2019) and fronts a uvicorn app on 127.0.0.1:8000. SSH on 22, `ufw` active. No PostgreSQL on the
host (ours runs in a container). The containers ship their own .NET 10 runtime, so the host Ubuntu version does not
matter to the app.

### 3.1 Its own user, invisible to kwatroserv (owner's rule, Dec 21)

The POS runs under **its own Linux user, `fursevenpos`**, and neither `fursevenpos` nor `kwatroserv` can see the other's files,
processes, containers or data.

| What | How it is kept apart |
|---|---|
| **Files** | `fursevenpos` is a service user with no password login and **no sudo**. Its home and the POS data (`/srv/tindahanmate`: database volume, `.env` secrets, backups staging, `/updates` files) are owned by `fursevenpos`, mode `700`. `kwatroserv`'s home is checked to be `700`/`750` too, so `fursevenpos` can't read it. |
| **Containers** | **Rootless Docker for `fursevenpos`**: its own Docker daemon running as `fursevenpos` (`systemctl --user`, kept running with `loginctl enable-linger fursevenpos`). It does **not** use the existing root Docker, so `docker ps` as `kwatroserv` never shows the POS containers and the POS user can't see or touch the Kwatro containers. The `docker` group step is **dropped**: membership in it equals root on the box. (Podman rootless is the alternative; Docker rootless keeps the same Compose file.) |
| **Processes** | `/proc` mounted with `hidepid=invisible` and a `proc` group for the admin: ordinary users only see their own processes; root services (Caddy, Docker, Ollama) are unaffected. Reversible by one line in `/etc/fstab`. |
| **Network** | The rootless daemon has its own private networks (no clash with 172.17–172.20.x). **PostgreSQL publishes no port.** The API and portal listen on **Unix sockets** in `/run/tindahanmate/` (directory group `caddy`, mode `750`, sockets `660`), so only Caddy can connect, not `kwatroserv` or any other local user. Fallback if a socket gives trouble: `127.0.0.1:5080/5081`, still protected by device tokens and portal sign-in. |
| **Memory and CPU** | Hard cap for everything `fursevenpos` runs via its systemd user slice (`MemoryMax=2.5G`, `CPUQuota=200%`), plus per-container limits: `tm-postgres` 1 GB (shared buffers 256 MB), `tm-api` 512 MB, `tm-portal` 512 MB, `cloudflared` 128 MB if used. The AI services keep their ~9 GB; ~6 GB is free today. |
| **NAS backups** | A **separate NAS share or folder with its own NAS login**, mounted only for `fursevenpos` at `/mnt/nas-tm` (`uid=fursevenpos`, `file_mode=0600`, `dir_mode=0700`, credentials file readable by root only). The existing `/mnt/nas` mount is not used, because a CIFS mount shows every file with the same owner. Backups are also encrypted (§3.3). |
| **Admin work** | Setup and Caddy changes are done by an account with sudo, running scripts Claude prepares (Claude never logs in). Note: any sudo account can still see everything; for strict separation, admin work should come from a **separate admin account** rather than `kwatroserv` (question 10). |

**Shared Caddy, separate apps.** Caddy (run by root) stays the only thing on 80/443. Step 4 adds one site block, reviewed
by the owner, checked with `caddy validate`, then `systemctl reload caddy` (reload keeps the current site up; the
Caddyfile is backed up first):

```
pos.fourseventechnology.com {
    handle /api/*     { reverse_proxy unix//run/tindahanmate/api.sock }
    handle /health    { reverse_proxy unix//run/tindahanmate/api.sock }
    handle /updates/* { root * /srv/tindahanmate/public
                        file_server }
    handle            { reverse_proxy unix//run/tindahanmate/portal.sock }
}
```

`/srv/tindahanmate/public` (update files only, nothing private) is the one folder Caddy may read, through the `caddy`
group.

**Steps 1–3 on the LAN**: Debug builds reach the API at `http://192.168.1.78:5082`, published by the rootless daemon on
the LAN address only (`ufw allow from 192.168.1.0/24 to any port 5082`), closed again at Step 4. CLAUDE.md allows plain
HTTP only in Debug builds and only to the configured dev host.

### 3.2 How stores reach it from outside (Step 4)

Caddy already holding 80/443 suggests the box may already be reachable from the internet. Which option fits depends
on that (question 1):

| Option | Cost | Router | DNS | When it fits |
|---|---|---|---|---|
| **A. Existing Caddy + port forwarding (if already working)** | Free | 80/443 already forwarded to 192.168.1.78 | Add an `A` record `pos` → the line's public IP at Hostinger (with a small dynamic-DNS script if the IP changes) | Recommended **if** the existing uvicorn site is already reachable from outside on its own domain: nothing new to open, Caddy gets the certificate by itself |
| **B. Cloudflare Tunnel** | Free | Nothing opened | The whole `fourseventechnology.com` DNS moves to Cloudflare (free plan; the CNAME-only setup needs the paid Business plan); website and email records copied first | Recommended **if** the line is behind CGNAT or the owner prefers no open ports. `cloudflared` sends traffic to Caddy (or straight to 127.0.0.1:5080/5081) |

Either way, the devices already work offline, so if the internet or the server is down, sales continue and upload
later. Rate limits read the real client address (`X-Forwarded-For` from Caddy, or `CF-Connecting-IP` with the tunnel).
With option B, **Cloudflare Access** (free) can also hide the portal's sign-in page from everyone but the owner.

### 3.3 Backups to the NAS

- Nightly `pg_dump`, compressed and **encrypted** (free `age` tool; the key is kept off the server, printed and on a USB
  stick), written to the POS's own NAS mount **`/mnt/nas-tm`** (§3.1): 14 daily + 12 monthly copies, plus one copy on the NVMe.
- The script **checks the NAS is really mounted** before writing (`mountpoint -q /mnt/nas-tm`), so a dropped mount never
  fills the local disk unnoticed; a failed or missing backup shows in the portal.
- Weekly automatic check that the newest backup restores into a scratch database. First full restore test before Step 4.
- **Built Dec 22 (owner asked for it early):** `scripts/04-nas-backup-mount.sh`, `scripts/tm-backup.sh` (run, verify,
  status, list, restore-test, restore, forget-key), user timers in `deployment/cloud/systemd/`. NAS folder
  `//192.168.0.99/LINUXServer/pos`. **Owner chose the existing NAS user** instead of a POS-only NAS login: the Linux mount
  is still private to `fursevenpos`, but other mounts of `LINUXServer` with that NAS user can see and delete (not read)
  the encrypted files. The weekly check restores a fresh dump (the private key is not on the server); the manual
  `restore-test` with the USB key checks a real encrypted backup. Offsite copy (rclone) and portal alerts still to do.
- The NAS is in the same building, so a fire or theft takes both. Optional **offsite** copy: the owner's Google Drive
  free storage through the free `rclone` tool (default **on**, weekly).
- Devices hold the first copy of every sale (plus their own one-file backups, Sprint 09); the server is a second copy,
  never the only one.

### 3.4 Power and UPS (question 9)

- The owner already has a UPS. A UPS with a USB cable to the server, and **NUT (Network UPS Tools, free)** to shut the server down cleanly on low
  battery; BIOS set to *power on after AC loss*. The router/modem and, if possible, the NAS on the UPS too.
- A power or internet cut never loses sales: devices keep everything in their outbox and upload when the server is back;
  the portal shows "last sync" per device.

### 3.5 Server hardening (owner runs the script, step by step)

- `ufw` (already active): only the rules above are added; SSH stays as it is. Automatic security updates
  (`unattended-upgrades`) if not already on.
- Secrets in `/srv/tindahanmate/.env` (owner `fursevenpos`, mode 600), never in git. The repo is public: only `.env.example` is committed.
- Alerts to the owner when a backup fails, the NAS is not mounted, or the disk is 80 % full.

## 4. Security (SECURITY.md applies in full)

- All traffic over HTTPS; release builds refuse plain HTTP.
- Tenant and branch always come from the authenticated device or portal user, never from IDs in the request.
- PostgreSQL row-level security as a second wall between accounts; the app uses a database role without DDL rights.
- Device tokens short-lived and rotated (already built); signed batches; rate limits on every endpoint.
- Personal data fields stay encrypted with AES-GCM in the cloud too (SC/PWD IDs, TINs); the portal shows them masked.
- Append-only audit trail in the cloud for portal sign-ins, edits, blocks and exports.
- No secrets in the repo: server secrets in a `.env` file on the server (mode 600), only `.env.example` in git.

## 5. Changes to the database and projects

- **Device (SQLite)**: `sync_outbox` gains attempt count, next try time, last error and sent time (one migration);
  a `sync_state` table for pull cursors and conflict notes; master-data rows gain a `version` column (Step 3).
- **Cloud (PostgreSQL)**: one table per synced record type (sales, sale lines, payments, stock movements and balances,
  customer ledger, cash movements, readings, expenses, purchase orders, services, open orders), devices and their
  public keys, portal users with MFA secrets, audit log, conflict log, parked events. EF Core migrations in
  `UniversalPOS.Infrastructure.Postgres`; integration tests with Testcontainers (free).
- **No new paid service.** Likely new free packages (each explained before it is added): Polly is already planned;
  a TOTP library for portal MFA (or ASP.NET Core Identity's built-in authenticator support, preferred).

## 6. Owner's questions (defaults in bold)

1. **Hosting.** Decided Dec 21: **the owner's Ubuntu server, behind its existing Caddy.** Open: is the uvicorn site
   behind Caddy already reachable from the internet on its own domain (router forwards 80/443 to 192.168.1.78)? If
   yes, **option A (port forwarding, nothing new to open)**; if not, or the line is behind CGNAT, **option B (Cloudflare
   Tunnel)**. Decided at Step 4; Steps 1–3 need neither.
2. **Who signs in to the portal?** Decided Dec 22: **the owner only.** No portal accounts for staff or store managers and
   no portal Users page; the owner's sign-in is made on the server (`tm-admin.sh portal-user create`).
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
9. **UPS.** Owner has one (Dec 21). Open: is its USB cable plugged into the server? Default: **connect it and let NUT
   shut the server down safely on low battery** (§3.4).
10. **Who does the admin (sudo) work on the server?** `kwatroserv` and `fursevenpos` can't see each other, but any account
    with sudo can see both. Default: **a separate admin account for sudo**, and `kwatroserv` keeps only what the Kwatro
    services need. Alternative: keep using `kwatroserv` for sudo (simpler, weaker separation).

## 7. Acceptance (each step tested on the PC)

- Step 1: two devices (PC + phone, or two PC databases) linked to the Ubuntu server over the LAN; sell offline, reconnect, all
  records arrive once; pushing the same batch twice adds nothing; a bad event is parked and the rest go through.
- Step 2: portal sign-in with authenticator code; dashboard numbers match each device's reports for the same day;
  blocking a device stops its sync.
- Step 3: change a price in the portal, it reaches both devices; edit the same product on a device and in the portal
  while offline, the portal wins and the conflict shows; restore a terminal from the cloud on a fresh install.
- Step 4: `https://pos.fourseventechnology.com` works from mobile data through the tunnel with no router port open;
  the existing Caddy site and containers still work; memory use of the POS stays under its limits; a UPS test
  (unplug) shuts the server down cleanly and it comes back; a backup
  restore test is recorded in `docs/ops/restore-log.md`.
