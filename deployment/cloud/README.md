# TindahanMate cloud on the owner's Ubuntu server (Sprint 10, Steps 1–3: LAN only)

Plan and reasons: `docs/SPRINT-10.md` §3. Claude never logs in to the server: the owner (or the admin account) runs
these commands. Nothing here holds a secret; the real `.env` is created on the server, mode 600.

What runs: `tm-postgres` (PostgreSQL 17, no published port, 1 GB cap) and `tm-api` (Cloud API, 512 MB cap,
read-only filesystem, non-root), under the user **`tmpos`** with its **own rootless Docker**. The root Docker,
Caddy, `kwatroserv` and the other containers are not touched. The API listens on `http://<LAN IP>:5082` for the
office LAN only.

## One-time setup (admin account with sudo)

```bash
git clone https://github.com/Furseven11/GenPOS.git /tmp/genpos-setup
cd /tmp/genpos-setup/deployment/cloud/scripts
sudo bash 01-create-tmpos-user.sh            # user tmpos, rootless Docker, /srv/tindahanmate, 2.5 GB / 2-core cap
sudo bash 02-lan-firewall.sh 192.168.1.0/24  # port 5082 from the office LAN only
sudo bash 03-hide-processes.sh <admin-user>  # optional: users see only their own processes
```

## Install and update (as tmpos)

```bash
sudo machinectl shell tmpos@ /bin/bash -lc 'git clone https://github.com/Furseven11/GenPOS.git /srv/tindahanmate/app'
sudo machinectl shell tmpos@ /bin/bash -lc 'bash /srv/tindahanmate/app/deployment/cloud/scripts/install.sh 192.168.1.78'
```

The first run creates `/srv/tindahanmate/.env` (random database password, new token signing key). Run the same
`install.sh` again to update; it pulls `main` (or `BRANCH=claude/... install.sh` to test a branch), rebuilds and
restarts. Database changes apply on start. Keep a copy of `.env` somewhere safe: a new signing key signs every device
out, and the password opens the database.

Check: `curl http://192.168.1.78:5082/api/health` from the PC says `"isHealthy":true`.

## Admin commands (as tmpos)

```bash
sudo machinectl shell tmpos@ /bin/bash -lc '/srv/tindahanmate/app/deployment/cloud/scripts/tm-admin.sh activation-code create --kind link-business --hours 24 --note "Office PC"'
... tm-admin.sh device list
... tm-admin.sh device revoke <device-id> --reason lost
... tm-admin.sh sync status          # per device: last upload, waiting, done, parked
... tm-admin.sh sync parked          # records the server set aside, with the reason
... tm-admin.sh sync retry-parked    # try parked records again after a fix
```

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
