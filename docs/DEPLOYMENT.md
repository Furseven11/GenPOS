# UniversalPOS — Hosting and deployment

> **Update (Sprint 10, Dec 21):** the owner chose to host on **their own Ubuntu server** instead of a Hostinger VPS,
> behind its existing Caddy, under its own user `fursevenpos` with rootless Docker. Plan: `docs/SPRINT-10.md` §3; scripts and
> steps: `deployment/cloud/README.md`. The VPS sections below stay as the alternative.
> **Update (Step 4, Dec 22):** reached from the internet through a free **Cloudflare Tunnel** to the POS's own front
> (`tm-edge`), not through the shared Caddy; DNS for the domain moves to Cloudflare (free plan). Owner steps:
> `deployment/cloud/STEP-4-INTERNET.md`.

## Decisions

| Item | Decision |
|---|---|
| Production domain | **`pos.fourseventechnology.com`** — DNS managed at **Hostinger** (owner's account) |
| Server | **Ubuntu Server LTS** VPS on Hostinger (KVM). Use the newest LTS that .NET 10 and the Docker images support |
| When | Not needed before Phase 6. Everything through Phase 5 runs on the owner's PC and the Z108 |
| Existing Hostinger Unlimited (shared) plan | Marketing site at `fourseventechnology.com` only. It cannot run the API or PostgreSQL |

## URL layout (single hostname, one certificate)

| URL | Served by |
|---|---|
| `https://pos.fourseventechnology.com/api/…` | ASP.NET Core Cloud API |
| `https://pos.fourseventechnology.com/` | Blazor Admin / monitoring portal |
| `https://pos.fourseventechnology.com/updates/…` | Signed APK/MSIX files + update manifest (static, read-only) |
| `https://pos.fourseventechnology.com/health` | Public liveness check (no data) |
| `http://localhost:5084` through SSH only | Provider portal (Sprint 16). Never public |
| `https://<server LAN address>:5443`, chosen PCs only | The same portal on the office network or VPN, off until switched on (`deployment/cloud/README.md`) |

Nginx routes by path. One DNS record and one Let's Encrypt certificate. API calls use bearer tokens; the
portal uses its own cookies scoped to `/` with `Secure; HttpOnly; SameSite=Strict`. If the API ever
needs its own host, move it to `api.pos.fourseventechnology.com` without changing the app (the base URL
is configuration).

## App configuration

- `ApiBaseUrl` per build configuration:
  - Debug: the owner's PC on the LAN, e.g. `http://192.168.x.x:5080/` (set in a local, git-ignored
    settings file).
  - Release: `https://pos.fourseventechnology.com/`.
- Cleartext HTTP is allowed **only in Debug builds and only to the configured dev host** via Android
  network security config. Release builds are HTTPS-only.
- The update checker reads `https://pos.fourseventechnology.com/updates/manifest.json` (stable/beta
  channels as separate files). **Until the VPS exists** (owner's choice, Dec 15, 2026) the `pos` subdomain and its
  `updates` folder live on the Hostinger shared plan as static files, uploaded by hand (docs/DEVELOPMENT.md §6c).
  When the VPS takes over, move the `pos` record to the VPS and serve the same folder; the app does not change.

## DNS (owner does this in Hostinger hPanel when the VPS exists)

- `A` record: `pos` → VPS IPv4 (and `AAAA` → IPv6 if the VPS has one). TTL 300 during setup, 3600 after.
- Add a `CAA` record allowing `letsencrypt.org` (optional hardening).
- Nothing else in the `fourseventechnology.com` zone changes (the main site and email stay as they are).

## VPS setup (Phase 6 — Claude prepares scripts, owner runs or approves each step)

1. Create the VPS with Ubuntu Server LTS; add the owner's SSH public key at creation. Note the IP.
2. Base hardening (`deployment/cloud/scripts/01-harden.sh`): create admin user with sudo, SSH key-only,
   disable root and password login, `ufw` allow 22/80/443 only, `fail2ban`, `unattended-upgrades`,
   time sync, swap file if RAM ≤ 4 GB.
3. Install Docker Engine + Compose plugin from Docker's official repository.
4. `deployment/cloud/docker-compose.yml` services:
   - `postgres` (official image, pinned major version, volume on local disk, **no published port**),
   - `api` (UniversalPOS.Cloud.Api, built by CI, pulled from GitHub Container Registry — private),
   - `admin` (UniversalPOS.Admin),
   - `nginx` (reverse proxy, ports 80/443, serves `/updates` read-only),
   - `certbot` (Let's Encrypt, auto-renew),
   - `backup` (nightly encrypted `pg_dump` → offsite).
5. Secrets in `/opt/universalpos/.env` (mode 600, owned by the service user): DB passwords for the
   migrator and app roles, JWT signing key, data-protection keys path, backup encryption key, offsite
   storage credentials. Never committed; `deployment/cloud/.env.example` documents the names only.
6. Database: create `universalpos` DB, `up_migrator` (DDL) and `up_app` (DML, RLS enforced) roles. Run EF
   migrations as a one-off job with the migrator role before starting the new API version.
7. DNS `A` record → wait for propagation → obtain certificate → enable HTTPS redirect and HSTS.
8. Smoke test: `/health`, `/api/health` (DB check), portal login with MFA, Z108 enrolment with an
   activation code, a test sync.
9. Backups: confirm the first offsite backup exists and **perform a restore test** into a scratch
   database. Record the result in `docs/ops/restore-log.md`.
10. Monitoring: external uptime check on `/health`; disk-space and certificate-expiry alerts by email.

Sizing: start with the smallest KVM plan that has ≥ 4 GB RAM for private use; upgrade the plan when
tenants or terminals grow.

## Deploying new versions (Phase 10)

- Tag `vX.Y.Z` → GitHub Actions builds and tests, pushes API/Admin images to GHCR, builds signed
  APK/MSIX, uploads them and the manifest to `/updates` over SSH with a deploy key restricted to that
  directory and the `docker compose pull && up -d` command.
- Production deploys require the owner's manual approval (GitHub environment protection rule).
- Database migrations must be backward compatible with the previous app version (devices update at
  different times).

## Rules for Claude

- Do not create, modify or log into the VPS, DNS or Hostinger account yourself. Prepare scripts, configs
  and step-by-step instructions; the owner runs them or explicitly approves each command.
- Never put the server IP, SSH keys, passwords or tokens in the repo. Use `.env.example` placeholders.
- Every server change is captured in `deployment/` (infrastructure as code) and documented here.
