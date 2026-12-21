# Sprint 10 — Server: sync, cloud API and monitoring portal (DRAFT, for the owner's approval)

Status: **draft, not approved, nothing built.** Written Dec 21, 2026 after the offline app track was finished
(Sprints 01–09, carinderia 08e Steps 1–4 and the separate Carinderia till, app 0.20.1). This is the owner's step 4
of Dec 20: plan the server for central monitoring and sync, and get approval before building.

**Revised Dec 21:** the owner chose to run the server on **their own always-on Ubuntu server** (LAN address
192.168.1.78, Docker already running other containers) instead of a paid VPS. §3 covers that server: outside access,
keeping clear of the existing containers, UPS and backups. No monthly hosting fee.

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
  portal as their own Compose project, kept apart from the existing containers (§3.2). In Steps 1–3 it is reached
  only on the LAN at `http://192.168.1.78:<port>` by Debug builds (CLAUDE.md allows plain HTTP only in Debug and only
  to the configured dev host). Nothing is open to the internet yet.
- **Installing and updating**: `git clone` of the public repo on the server and `docker compose up -d --build`, from a
  script the owner runs. No secrets in the repo; server secrets in `/opt/tindahanmate/.env` (mode 600).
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

### Step 4 — Open it to the stores over the internet (owner approves each step)

- Scripts and instructions only (CLAUDE.md and `docs/DEPLOYMENT.md` rules: Claude never logs into the server, the
  router, DNS, Cloudflare or Hostinger; the owner runs or approves each command).
- **Cloudflare Tunnel** (free) gives `https://pos.fourseventechnology.com` from anywhere with no open router ports
  (§3.1). Release builds switch to that HTTPS address.
- Nightly encrypted backups and a **restore test** recorded in `docs/ops/restore-log.md` before real store data goes up
  (§3.4). UPS with automatic safe shutdown (§3.3).
- The `/updates` folder moves from the shared hosting to the Ubuntu server (same URL); the app does not change.

## 3. The Ubuntu server (owner's own, always on)

From the owner's `ifconfig`: wired LAN `enp3s0` 192.168.1.78/24 behind the router (private address, no public IP on the
box), Wi-Fi unused, Docker running with its own networks 172.17.0.0/16 (`docker0`), 172.18.0.0/16, 172.19.0.0/16 and
172.20.0.0/16 (`br-kwatro-front`) and four running containers.

### 3.1 How stores reach it from outside

| Option | Cost | Works behind CGNAT | Router ports | Notes |
|---|---|---|---|---|
| **A. Cloudflare Tunnel (recommended)** | Free | Yes | None opened | A small `cloudflared` container makes an outgoing connection to Cloudflare; HTTPS certificate, DDoS protection and the home IP stay hidden. On Cloudflare's free plan the **whole `fourseventechnology.com` DNS must move to Cloudflare** (nameserver change at Hostinger; the partial "CNAME only" setup needs Cloudflare's paid Business plan). The existing records (website, Hostinger email MX/SPF/DKIM, the `pos` record) are copied first, so the site and email keep working. |
| B. Port forwarding 443 + dynamic DNS | Free if the ISP gives a public IP | No | 443 forwarded to the server | Many PH lines are behind CGNAT, which makes this impossible unless the ISP gives a public (often paid static) IP. Needs a dynamic-DNS script for the `pos` record and Let's Encrypt on the server. The home IP is exposed. |
| C. A VPN for staff only (e.g. WireGuard) | Free | Only with a public IP or a relay | One UDP port | Fine for the owner's own phones, not for many store devices or the portal from any browser. |

**Recommendation: A.** The devices already work offline, so if the internet or the server is down, sales continue and
upload later. Extra free protection: **Cloudflare Access** in front of the portal (only the owner's email can even see
the sign-in page); the device API is not put behind Access, it has its own device tokens. Rate limits read the real
client address from Cloudflare's `CF-Connecting-IP` header.

### 3.2 Keeping clear of the existing containers

- Its own Compose project (`tindahanmate`) and its own network with a fixed subnet that none of the existing networks
  use (default `172.30.10.0/24`; the script checks `docker network ls` first and stops if it clashes).
- **PostgreSQL publishes no port** at all; only the API and portal containers can reach it.
- In Steps 1–3 one port is published on the LAN address only (default `192.168.1.78:5080`; the script checks with
  `ss -ltn` that it is free). In Step 4 `cloudflared` reaches the services by container name, so **ports 80/443 are not
  taken** from whatever already runs there (e.g. a proxy on `br-kwatro-front`).
- Memory and CPU limits per container, `restart: unless-stopped`, log size limits, data in named volumes under
  `/opt/tindahanmate`. Names start with `tm-` so they are easy to tell apart. Nothing in the existing containers changes.

### 3.3 Power and UPS

- A UPS with a USB cable to the server, and **NUT (Network UPS Tools, free)** to shut the server down cleanly when the
  battery runs low; BIOS set to *power on after AC loss* so it comes back by itself. The router/modem on the UPS too.
- A power or internet cut never loses sales: devices keep everything in their outbox and upload when the server is back.
  The portal shows "last sync" per device so a long gap is visible.

### 3.4 Backups

- Nightly `pg_dump`, compressed and **encrypted** (free `age` tool; the key is kept off the server, printed and on a USB
  stick), kept 14 days + 12 monthly copies.
- Three places: the server disk, a **second disk or USB drive** in the server, and **offsite** (default: the owner's
  Google Drive free storage through the free `rclone` tool; alternative: the Hostinger shared hosting space over SFTP).
- Weekly automatic check that the newest backup restores into a scratch database; a failure shows in the portal.
  First full restore test before Step 4 goes live.
- Devices hold the first copy of every sale (plus their own one-file backups, Sprint 09); the server is a second copy,
  never the only one.

### 3.5 Server hardening (owner runs the script, step by step)

- Automatic security updates (`unattended-upgrades`); `ufw` firewall: SSH from the LAN only, the LAN port for Steps
  1–3, nothing else inbound (the tunnel needs no inbound port).
- SSH with keys only, no root login. A separate Linux user `tindahanmate` owns `/opt/tindahanmate`.
- Alerts to the owner when the disk is 80 % full, a backup fails or the tunnel is down.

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

1. **Hosting.** Decided Dec 21: **the owner's Ubuntu server.** Still open: **outside access by Cloudflare Tunnel
   (option A, moves the domain's DNS to Cloudflare, free)**, or B/C in §3.1. Before Step 1 the owner sends the output of
   `lsb_release -a`, `free -h`, `df -h`, `docker ps --format '{{.Names}} {{.Ports}}'` and `sudo ss -ltnp` (no
   passwords or keys), so the scripts fit the box. Also: is a UPS there already, and is there a second disk or USB
   drive for backups?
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

## 7. Acceptance (each step tested on the PC)

- Step 1: two devices (PC + phone, or two PC databases) linked to the Ubuntu server over the LAN; sell offline, reconnect, all
  records arrive once; pushing the same batch twice adds nothing; a bad event is parked and the rest go through.
- Step 2: portal sign-in with authenticator code; dashboard numbers match each device's reports for the same day;
  blocking a device stops its sync.
- Step 3: change a price in the portal, it reaches both devices; edit the same product on a device and in the portal
  while offline, the portal wins and the conflict shows; restore a terminal from the cloud on a fresh install.
- Step 4: `https://pos.fourseventechnology.com` works from mobile data through the tunnel with no router port open;
  the existing containers still work; a UPS test (unplug) shuts the server down cleanly and it comes back; a backup
  restore test is recorded in `docs/ops/restore-log.md`.
