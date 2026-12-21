# Sprint 10 — Server: sync, cloud API and monitoring portal (DRAFT, for the owner's approval)

Status: **draft, not approved, nothing built.** Written Dec 21, 2026 after the offline app track was finished
(Sprints 01–09, carinderia 08e Steps 1–4 and the separate Carinderia till, app 0.20.1). This is the owner's step 4
of Dec 20: plan the server for central monitoring and sync, and get approval before building.

**Revised Dec 21:** the owner chose to run the server on **their own always-on Ubuntu server** (LAN address
192.168.1.78, Docker already running other containers) instead of a paid VPS. §3 covers that server: outside access,
fitting in behind the existing Caddy, memory limits next to the AI services, NAS backups and UPS. No monthly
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
  portal as their own Compose project with memory limits, kept apart from the existing containers (§3.1). In Steps 1–3
  it is reached only on the LAN at `http://192.168.1.78:5082` by Debug builds (CLAUDE.md allows plain HTTP only in Debug and only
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
- `https://pos.fourseventechnology.com` through the **existing Caddy** (one new site block), reached from outside by
  port forwarding or Cloudflare Tunnel (§3.2). Release builds switch to that HTTPS address.
- Nightly encrypted backups to the NAS and a **restore test** recorded in `docs/ops/restore-log.md` before real store
  data goes up (§3.3). UPS with automatic safe shutdown (§3.4).
- The `/updates` folder moves from the shared hosting to the Ubuntu server (same URL); the app does not change.

## 3. The Ubuntu server (owner's own, always on)

Survey of Dec 21 (read-only): **Ubuntu 26.04.1 LTS**, 4 CPU cores, 15 GB RAM of which about 9 GB is used by the
owner's AI services (Ollama about 5.4 GB, a speech service about 3.8 GB), so **about 6 GB is free**; 4 GB swap. NVMe
disk with 845 GB free. A **14 TB NAS** (7.5 TB free) is mounted at `/mnt/nas`. Wired LAN 192.168.1.78 behind the
router. Docker is installed with other projects on 172.17–172.20.x networks. **Caddy** already owns ports 80 and 443
(admin on 127.0.0.1:2019) and fronts a uvicorn app on 127.0.0.1:8000. SSH on 22, `ufw` active. No PostgreSQL on the
host (ours runs in a container). The containers ship their own .NET 10 runtime, so the host Ubuntu version does not
matter to the app.

### 3.1 Fitting in with what is already there

- **Behind the existing Caddy, not beside it.** The POS never binds 80/443. The API and portal containers publish only
  on `127.0.0.1` (defaults `127.0.0.1:5080` API, `127.0.0.1:5081` portal; the script checks with `ss -ltn` that they
  are free and stops if not). Step 4 adds one site block to the Caddyfile, which Caddy serves with its automatic HTTPS:

  ```
  pos.fourseventechnology.com {
      handle /api/*     { reverse_proxy 127.0.0.1:5080 }
      handle /health    { reverse_proxy 127.0.0.1:5080 }
      handle /updates/* { root * /opt/tindahanmate/updates
                          file_server }
      handle            { reverse_proxy 127.0.0.1:5081 }
  }
  ```

  The owner reviews the change, then `caddy validate` and `systemctl reload caddy` (reload, not restart, so the
  existing site keeps running). A backup copy of the Caddyfile is taken first.
- **Own Compose project and network**: project `tindahanmate`, containers named `tm-postgres`, `tm-api`, `tm-portal`,
  network on a fixed unused subnet (default `172.30.10.0/24`; the script checks `docker network ls` first).
  **PostgreSQL publishes no port**; only `tm-api` and `tm-portal` reach it. Nothing in the existing projects changes.
- **Memory limits** so the POS can never starve the AI services (or the reverse): `tm-postgres` 1 GB (shared buffers
  256 MB), `tm-api` 512 MB, `tm-portal` 512 MB, `cloudflared` 128 MB if used: about **2.2 GB at most**, leaving
  headroom in the ~6 GB free. CPU limit 1.5 cores each. Log size limits and `restart: unless-stopped`.
- **Docker permission**: the `kwatroserv` user is not in the `docker` group yet. One-time step:
  `sudo usermod -aG docker kwatroserv`, then sign out and in. Note: the docker group is equivalent to root on that box;
  the alternative is to keep running the scripts with `sudo`. Default: **add the group** (the account is already the
  admin).
- **Steps 1–3 on the LAN**: Debug builds reach the API at `http://192.168.1.78:5082`, a LAN-only port (`ufw allow from
  192.168.1.0/24 to any port 5082`), closed again at Step 4. CLAUDE.md allows plain HTTP only in Debug builds and only to
  the configured dev host.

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
  stick), written to **`/mnt/nas/tindahanmate-backups`**: 14 daily + 12 monthly copies, plus one copy on the NVMe.
- The script **checks the NAS is really mounted** before writing (`mountpoint -q /mnt/nas`), so a dropped mount never
  fills the local disk unnoticed; a failed or missing backup shows in the portal.
- Weekly automatic check that the newest backup restores into a scratch database. First full restore test before Step 4.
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
- Secrets in `/opt/tindahanmate/.env` (mode 600), never in git. The repo is public: only `.env.example` is committed.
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
9. **UPS.** Owner has one (Dec 21). Open: is its USB cable plugged into the server? Default: **connect it and let NUT
   shut the server down safely on low battery** (§3.4).
10. **Docker group** for `kwatroserv`: **add it** (§3.1), or run the scripts with `sudo`.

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
