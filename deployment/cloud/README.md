# TindahanMate cloud on the owner's Ubuntu server (Sprint 10, Steps 1–3: LAN only)

Plan and reasons: `docs/SPRINT-10.md` §3. Using Claude Code on the server? Give it `SERVER-SETUP-FOR-CLAUDE-CODE.md`. Claude never logs in to the server: the owner (or the admin account) runs
these commands. Nothing here holds a secret; the real `.env` is created on the server, mode 600.

What runs: `tm-provider` (provider portal, on the server itself and, if switched on, for chosen PCs, see below), `tm-postgres` (PostgreSQL 17, no published port, 1 GB cap), `tm-api` (Cloud API, 512 MB cap) and
`tm-portal` (owner portal, 512 MB cap), both read-only and non-root, under the user **`fursevenpos`** with its **own
rootless Docker**. The root Docker, Caddy, `kwatroserv` and the other containers are not touched. On the office LAN
only: the API at `http://<LAN IP>:5082`, the portal at `http://<LAN IP>:5083`.

## One-time setup (admin account with sudo)

```bash
git clone -b claude/project-thread-mx0cnc https://github.com/Furseven11/GenPOS.git /tmp/genpos-setup   # main once PR 13 is merged
cd /tmp/genpos-setup/deployment/cloud/scripts
sudo bash 01-create-pos-user.sh            # user fursevenpos, rootless Docker, /srv/tindahanmate, 2.5 GB / 2-core cap
sudo bash 02-lan-firewall.sh 192.168.0.0/24 192.168.1.0/24  # ports 5082/5083 from the two office subnets only
sudo bash 03-hide-processes.sh posadmin  # optional: users see only their own processes
```

## Install and update (as fursevenpos)

```bash
sudo machinectl shell fursevenpos@ /bin/bash -lc 'git clone -b claude/project-thread-mx0cnc https://github.com/Furseven11/GenPOS.git /srv/tindahanmate/app'
sudo machinectl shell fursevenpos@ /bin/bash -lc 'BRANCH=claude/project-thread-mx0cnc bash /srv/tindahanmate/app/deployment/cloud/scripts/install.sh 192.168.1.78'
```

The first run creates `/srv/tindahanmate/.env` (random database password, new token signing key). Run the same
`install.sh` again to update; it pulls `main` (or `BRANCH=claude/... install.sh` to test a branch), rebuilds and
restarts. If the update of the database fails, it says so and starts the version that ran before. Database changes are applied by a short-lived `tm-migrate` container before the API and portal start again. Keep a copy of `.env` somewhere safe: a new signing key signs every device
out, and the password opens the database.

Check: `curl http://192.168.1.78:5082/api/health` from the PC says `"isHealthy":true`.

## Admin commands (as fursevenpos)

```bash
sudo machinectl shell fursevenpos@ /bin/bash -lc '/srv/tindahanmate/app/deployment/cloud/scripts/tm-admin.sh activation-code create --kind link-business --hours 24 --note "Office PC"'
... tm-admin.sh device list
... tm-admin.sh device revoke <device-id> --reason lost
... tm-admin.sh sync status          # per device: last upload, waiting, done, parked
... tm-admin.sh sync parked          # records the server set aside, with the reason
... tm-admin.sh sync retry-parked    # try parked records again after a fix
```

Each command runs in its own short-lived container and is written to the audit log.

## Who may see what in the database

| Login | Used by | Can |
|---|---|---|
| `tm_api` | tm-api | read and write rows of the signed-in device's business only |
| `tm_portal` | tm-portal | read and write rows of the signed-in owner's business only |
| `tm_migrate` | `install.sh` only | change tables |
| `tm_provider` | tm-provider | manage clients' plans, modules, devices and sign-in links; **no** client table |
| `tm_visit` | tm-provider | read some report columns of one business, only while its owner allows it |
| `tm_support` | `tm-admin.sh` only | see every business, for support |
| `POSTGRES_USER` | backups and `tm-db-roles.sh` | everything (superuser) |

PostgreSQL itself refuses rows of another business (row-level security on every table), so a mistake in the API or portal
can't show one business's records to another. Rights are in `db-roles.sql`; `tm-db-roles.sh` applies them again.

**One business lost records?** `tm-backup.sh restore-account <backup> --key <USB key> --business CODE --yes` puts back
that business's records that are in the backup but missing now. It changes no existing record and no other business.

## Owner portal (Step 2)

1. After the first device is linked, find the business code: `tm-admin.sh device list` (the part before `/`).
2. `tm-admin.sh portal-user create --tenant <CODE> --email <your email> --name "<your name>"` prints a temporary
   password once.
3. On a PC or phone on the office Wi-Fi open `http://192.168.1.78:5083`, sign in, choose your own password and scan
   the QR code with a free authenticator app (Google Authenticator, Microsoft Authenticator or Aegis). From then on:
   email, password and the 6-digit code.
4. Forgot the password: *Forgot your password?* on the sign-in page (needs the mailbox in `.env`). Lost the phone, or no mailbox:
   `tm-admin.sh portal-user reset --email <your email>`.

### Sign in with Google (optional)

Google is a second way to do the first half of sign-in, for an owner account that already exists and has finished
setup. Signing in never creates an account (sign-up is its own page, closed by default: [SIGN-UP.md](SIGN-UP.md)), and the 6-digit authenticator code is still asked after Google. The first Google
sign-in links that Google account (its email must be the owner email, verified by Google); `portal-user reset` unlinks it.

Google only accepts return addresses on **HTTPS with a real domain**, or `localhost`. So on the office LAN address
(`http://192.168.1.78:5083`) it can't work. Two ways:
- **Before Step 4, to try it:** from your PC run `ssh -L 5083:192.168.1.78:5083 posadmin@192.168.1.78`, then open
  `http://localhost:5083` on that PC.
- **From Step 4:** `https://pos.fourseventechnology.com` (the portal is then served over HTTPS through the tunnel).

Steps (free, Google Cloud Console, signed in with your own Google account):
1. Create a project, then *Google Auth Platform › Branding*: app name TindahanMate, your support email.
   *Audience*: External; while testing, add your own Gmail as a test user.
2. *Clients › Create client › Web application*. Authorized redirect URIs: `http://localhost:5083/signin-google`
   (tunnel test) and, from Step 4, `https://pos.fourseventechnology.com/signin-google`.
3. Copy the client ID and secret into `/srv/tindahanmate/.env` as `PORTAL_GOOGLE_CLIENT_ID` and
   `PORTAL_GOOGLE_CLIENT_SECRET` (as fursevenpos, `nano`; never paste the secret into chat), then run `install.sh` again.
4. The sign-in page now shows **Sign in with Google**. Only the scopes `openid` and `email` are asked.

The `tm-portal-keys` volume holds the keys for sign-in cookies and the encrypted authenticator secrets. Don't delete
it; if it is lost, everyone sets up the authenticator again (step 4).

## Provider portal

Your own portal over all clients (`docs/SPRINT-16.md`). It is never on the internet. There are two ways in, both with your password and
authenticator code.

Once, on the server, make your sign-in (it prints a temporary password once):
`... tm-admin.sh provider-user create --email <your email> --name "<your name>"`

### A. From the PCs you choose, on the office network or its VPN

Off until you switch it on. Encrypted, at `https://192.168.1.78:5443`; every device that is not on your list is stopped by the firewall.
As posadmin on the server:

```bash
sudo bash /srv/tindahanmate/app/deployment/cloud/scripts/06-provider-lan.sh on     # first time; later: sudo tm-admin-portal on
sudo tm-admin-portal allow 192.168.0.111 "Office PC"
sudo tm-admin-portal pc        # prints one line to paste in PowerShell on each PC, so it trusts the portal's certificate
```

| Command (`sudo tm-admin-portal ...`) | Does |
|---|---|
| `tries` | Addresses that were stopped in the last hour. Open the address on a new PC first, then look here: this is the address to allow, also over VPN |
| `allow <address> "<name>"` / `remove <address>` / `list` | Who may reach the sign-in page. A range up to /24 is possible, for example a VPN's own |
| `off` / `on` | Close or open it. The list is kept; way B always works |
| `renew` | New certificate, after 2 years or when `tm-watch.sh` says so. Every PC then needs the new `pc` line |

- Give an allowed PC a fixed address in the router. Otherwise its address can pass to another device, which then reaches the sign-in page.
- If the VPN shows every user under the router's address, allowing that address lets all VPN users reach the sign-in page.
- A phone or tablet shows a certificate warning, because the line is for Windows only.
- Switching it on or off restarts `tm-provider` only. Updates with `install.sh` keep it as it is.

### B. Through SSH, from a device that has an SSH key for this server

1. Once, on the server as posadmin: let SSH pass this one port and nothing else. Without it the tunnel says
   `administratively prohibited: open failed` when the server's SSH settings block forwarding.

   ```bash
   sudo tee /etc/ssh/sshd_config.d/60-provider-portal.conf >/dev/null <<'EOF'
   Match User posadmin
       AllowTcpForwarding local
       PermitOpen 127.0.0.1:5084
   EOF
   sudo sshd -t && sudo systemctl reload ssh
   sudo sshd -T -C user=posadmin,host=localhost,addr=127.0.0.1 | grep -iE 'allowtcpforwarding|permitopen'   # local, 127.0.0.1:5084
   ```

   Keep the SSH window you have open until a second one signs in. To undo: delete the file and reload ssh again.
2. On the office PC (PowerShell) or the tablet (Termux), open the tunnel and leave it open:
   `ssh -N -L 5084:127.0.0.1:5084 posadmin@192.168.1.78`
3. On the same device open `http://localhost:5084`. The first time, choose your own password and scan the QR code with an authenticator app.
4. Finished: sign out, then close the tunnel with Ctrl+C.

Lost the password or phone: `tm-admin.sh provider-user reset --email <your email>`. Someone leaves: `provider-user disable`.
Never publish port 5084 (not encrypted) on another address, and never add `tm-provider`, port 5084 or port 5443 to Caddy, the tunnel or the router's port forwarding.

Emailed links for owners need the mailbox in `.env` (`SMTP_USER`, `SMTP_PASSWORD`, see [SIGN-UP.md](SIGN-UP.md)); sign-up can stay closed.

## Owner sign-up, trials and plans (Sprint 11)

Closed by default. [SIGN-UP.md](SIGN-UP.md): what to fill in before opening it, how to try it, and the commands for trials and plans.

## Alerts and logs (Sprint 18)

```bash
... tm-watch.sh status       # database, API, portals, internet, disk, backup: fine or not
... tm-watch.sh test-mail    # after filling SMTP_PASSWORD and ALERT_EMAIL in .env
... tm-logs.sh               # warnings and errors of the last 24 hours
... tm-logs.sh <reference>   # everything about one request, by the reference on an error page
... tm-logs.sh --help
```

`install.sh` turns the check on (`tm-watch.timer`, every 5 minutes). A server that is off can't email: also make one free check from outside
on `https://pos.fourseventechnology.com/api/health`, for example with UptimeRobot. Logs are kept 30 days in the volumes `tm-api-logs`,
`tm-portal-logs` and `tm-provider-logs`. They hold addresses and technical errors, so treat them as private.

`tm-pictures` holds product pictures on their way to the counters (docs/SPRINT-42.md). It is in no backup on purpose; it may be empty after a restore.

## Backups to the NAS

Nightly at 02:30, encrypted, to the NAS folder `LINUXServer/pos` (owner's choice, Dec 22), mounted for `fursevenpos`
only at `/mnt/nas-tm`. Each backup is one file holding the database dump, `.env` and the portal keys volume, encrypted
with `age` to a key whose private half is kept **off the server** (USB stick + a second safe place). 14 daily and 12
monthly copies on the NAS, the newest one also on the server. Every Sunday a fresh dump is restored into a throwaway
database to prove it works.

1. `sudo bash 04-nas-backup-mount.sh //192.168.0.99/LINUXServer/pos` (asks for the NAS user and password; uses the
   existing NAS user, so anything else mounting `LINUXServer` with it can see and delete, but not read, the files).
2. As `fursevenpos`, `install.sh` again: turns on `tm-backup.timer` and `tm-backup-verify.timer`.
3. Copy `/srv/tindahanmate/backup-key/tindahanmate-backup.key` to a USB stick and a second safe place, then
   `tm-backup.sh run`, then `tm-backup.sh restore-test /mnt/nas-tm/daily/<file> --key <usb copy>` (first restore test),
   then `tm-backup.sh forget-key`.
4. Daily check: `tm-backup.sh status`. Restore: `tm-backup.sh restore <file> --key <usb copy> --yes-replace-live-data`
   (saves the current database first, encrypted, then stops the API and portal while it restores).

Losing the private key means no backup can be opened. Losing the NAS still leaves the newest copy on the server and
every sale on the devices.

## Pointing a Debug build at the server

1. `src/Clients/UniversalPOS.App/appsettings.local.json` (git-ignored) on the PC: `{ "ApiBaseUrl": "http://192.168.1.78:5082/" }`.
   **It is compiled into the app**, only in a **Debug** build. After creating or changing it: Visual Studio
   *Build › Rebuild Solution* (Debug), then run that Debug build (F5, or the exe under `bin\Debug\…`). The installed
   TindahanMate (Release) ignores it and keeps `https://pos.fourseventechnology.com/`, which gives **404 / can't connect**
   until Step 4.
2. Android Debug only: add the IP to `Platforms/Android/Resources/xml/network_security_config_debug.xml` (local change, don't commit).
3. Settings › Cloud account › Link with the activation code, then Settings › Sync with the cloud.

Release builds keep `https://pos.fourseventechnology.com/` and refuse plain HTTP; that address works from Step 4.

## Internet access, offsite copy and UPS (Step 4)

See [STEP-4-INTERNET.md](STEP-4-INTERNET.md): Cloudflare Tunnel to https://pos.fourseventechnology.com (no router or
shared Caddy change), `tm-backup.sh offsite` with rclone, and `scripts/05-ups-nut.sh`.

## The Beta copy

A second, separate copy on the same machine for testing updates first: `scripts/tm-beta.sh` with `docker-compose.beta.yml`.
Steps are in [docs/BETA.md](../../docs/BETA.md), part 3. It never uses this folder's `.env`, volumes or tunnel.

## Stop or remove

```bash
... docker compose --env-file /srv/tindahanmate/.env -f /srv/tindahanmate/app/deployment/cloud/docker-compose.yml down   # stop, data kept
```

Never add `-v` to `down` and never delete the `tm-pgdata` volume: that is the cloud copy of every sale. Devices
keep their own records either way.
