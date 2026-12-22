# TindahanMate cloud on the owner's Ubuntu server (Sprint 10, Steps 1–3: LAN only)

Plan and reasons: `docs/SPRINT-10.md` §3. Using Claude Code on the server? Give it `SERVER-SETUP-FOR-CLAUDE-CODE.md`. Claude never logs in to the server: the owner (or the admin account) runs
these commands. Nothing here holds a secret; the real `.env` is created on the server, mode 600.

What runs: `tm-postgres` (PostgreSQL 17, no published port, 1 GB cap), `tm-api` (Cloud API, 512 MB cap) and
`tm-portal` (owner portal, 512 MB cap), both read-only and non-root, under the user **`fursevenpos`** with its **own
rootless Docker**. The root Docker, Caddy, `kwatroserv` and the other containers are not touched. On the office LAN
only: the API at `http://<LAN IP>:5082`, the portal at `http://<LAN IP>:5083`.

## One-time setup (admin account with sudo)

```bash
git clone -b claude/project-thread-mx0cnc https://github.com/Furseven11/GenPOS.git /tmp/genpos-setup   # main once PR 13 is merged
cd /tmp/genpos-setup/deployment/cloud/scripts
sudo bash 01-create-pos-user.sh            # user fursevenpos, rootless Docker, /srv/tindahanmate, 2.5 GB / 2-core cap
sudo bash 02-lan-firewall.sh 192.168.1.0/24  # port 5082 from the office LAN only
sudo bash 03-hide-processes.sh <admin-user>  # optional: users see only their own processes
```

## Install and update (as fursevenpos)

```bash
sudo machinectl shell fursevenpos@ /bin/bash -lc 'git clone -b claude/project-thread-mx0cnc https://github.com/Furseven11/GenPOS.git /srv/tindahanmate/app'
sudo machinectl shell fursevenpos@ /bin/bash -lc 'BRANCH=claude/project-thread-mx0cnc bash /srv/tindahanmate/app/deployment/cloud/scripts/install.sh 192.168.1.78'
```

The first run creates `/srv/tindahanmate/.env` (random database password, new token signing key). Run the same
`install.sh` again to update; it pulls `main` (or `BRANCH=claude/... install.sh` to test a branch), rebuilds and
restarts. Database changes apply on start. Keep a copy of `.env` somewhere safe: a new signing key signs every device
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

## Owner portal (Step 2)

1. After the first device is linked, find the business code: `tm-admin.sh device list` (the part before `/`).
2. `tm-admin.sh portal-user create --tenant <CODE> --email <your email> --name "<your name>"` prints a temporary
   password once.
3. On a PC or phone on the office Wi-Fi open `http://192.168.1.78:5083`, sign in, choose your own password and scan
   the QR code with a free authenticator app (Google Authenticator, Microsoft Authenticator or Aegis). From then on:
   email, password and the 6-digit code.
4. Forgot the password or lost the phone: `tm-admin.sh portal-user reset --email <your email>`.

The `tm-portal-keys` volume holds the keys for sign-in cookies and the encrypted authenticator secrets. Don't delete
it; if it is lost, everyone sets up the authenticator again (step 4).

## Pointing a Debug build at the server

1. `src/Clients/UniversalPOS.App/appsettings.local.json` (git-ignored) on the PC: `{ "ApiBaseUrl": "http://192.168.1.78:5082/" }`.
2. Android Debug only: add the IP to `Platforms/Android/Resources/xml/network_security_config_debug.xml` (local change, don't commit).
3. Settings › Cloud account › Link with the activation code, then Settings › Sync with the cloud.

Release builds keep `https://pos.fourseventechnology.com/` and refuse plain HTTP; that address works from Step 4.

## Stop or remove

```bash
... docker compose --env-file /srv/tindahanmate/.env -f /srv/tindahanmate/app/deployment/cloud/docker-compose.yml down   # stop, data kept
```

Never add `-v` to `down` and never delete the `tm-pgdata` volume: that is the cloud copy of every sale. Devices
keep their own records either way.
