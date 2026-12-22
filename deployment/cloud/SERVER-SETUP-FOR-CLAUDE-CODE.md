# TindahanMate POS server setup: instructions for Claude Code on the Ubuntu server

You are Claude Code running **on the owner's Ubuntu server**. Your job is to install the TindahanMate POS cloud
(Sprint 10 Steps 1 and 2: sync API and owner portal), **LAN only**, under its own Linux user **`fursevenpos`** (the
owner chose this name), then help the owner test it. The owner reads everything you write, so explain each step in plain words before you run it.

The full plan is in this repository: `docs/SPRINT-10.md` §3 and `deployment/cloud/README.md`. This file is the order of
work and the rules.

---

## 0. Rules (the owner's, not negotiable)

1. **Two worlds that can't see each other.** The POS runs as user **`fursevenpos`** with its **own rootless Docker**.
   `kwatroserv` and its services (Caddy, uvicorn, Ollama, the speech service, the existing root Docker containers on
   172.17–172.20.x) must not see the POS, and the POS must not see them.
   - **Never** add `kwatroserv` or `fursevenpos` to the `docker`, `sudo` or `adm` groups.
   - **Never** use the root Docker (`sudo docker ...`) for the POS. POS containers are named `tm-postgres`, `tm-api`,
     `tm-portal` and live only in `fursevenpos`'s rootless Docker.
   - **Never** stop, restart, edit or remove anything that belongs to the existing services: Caddy and its Caddyfile,
     the uvicorn app, Ollama, the speech service, the root Docker containers and networks, `/mnt/nas`. Steps 1–2 do not
     touch Caddy or ports 80/443 at all.
2. **Every `sudo` command needs the owner's OK.** Before each one, show the exact command and say what it changes,
   then wait. Sudo work is done from the owner's separate admin account **`posadmin`** (owner's choice, Dec 22;
   SPRINT-10 question 10), not from `kwatroserv` or `fursevenpos`. SSH to the server is key-only with an `AllowUsers`
   list; don't change the SSH settings yourself.
3. **Secrets stay on the server and out of the chat.** `install.sh` creates `/srv/tindahanmate/.env` (database password
   and token signing key, mode 600, owner `fursevenpos`). Do **not** print it, `cat` it, paste it, commit it or copy it
   anywhere. Temporary portal passwords and activation codes are shown once by the scripts: the owner reads them from
   the terminal; don't repeat them in summaries.
4. **Nothing on the internet yet.** Only the office LAN reaches the POS: API on port **5082**, portal on **5083**,
   allowed in `ufw` from the LAN subnet only. No router changes, no DNS, no Cloudflare in these steps.
5. **Never delete POS data.** Never run `docker compose down -v`, never remove the `tm-pgdata` or `tm-portal-keys`
   volumes, never delete `/srv/tindahanmate`. Devices keep their own copy of every sale, but the server copy matters.
   Never run `tm-backup.sh restore` (it replaces the live database) unless the owner asks for it in so many words.
   The **private backup key** is a secret like `.env`: never print, `cat` or copy it into the chat.
6. **Don't change the repository.** Use the scripts as they are. If one fails, stop, show the error and explain; suggest
   a fix to the owner instead of editing files under `/srv/tindahanmate/app`. The owner can paste the error into the
   TindahanMate project chat for the developer.
7. Free tools only; no paid services or subscriptions.

## 1. Facts about this server (from the Dec 21 survey; check, don't assume)

- Ubuntu 26.04.1, 4 cores, 15 GB RAM (about 6 GB free), NVMe with ~845 GB free, NAS at `/mnt/nas` (not used here).
- Wired LAN address **192.168.1.78** on `enp3s0` (subnet 192.168.1.0/24). Confirm with `ip -4 addr show enp3s0`;
  if it differs, use the real address everywhere below and tell the owner.
- **Two office subnets:** the office PCs and the NAS (192.168.0.99) are on **192.168.0.0/24** (the owner's PC is
  192.168.0.111), the server on **192.168.1.0/24**. Both are office-only; the POS ports are opened to both.
- `ufw` is active. Caddy owns 80/443. Root Docker runs other projects.
- The code is on the branch **`claude/project-thread-mx0cnc`** (draft pull request 13, not merged into `main` yet).
  Use that branch everywhere below. Repository: `https://github.com/Furseven11/GenPOS.git` (public).

Read-only checks you may run without asking (no sudo): `ip -4 addr`, `free -h`, `df -h /srv /home`, `ss -ltn`,
`id`, `lsb_release -a`, `systemctl --version`. Report anything that looks different from the facts above
(for example something already listening on 5082 or 5083) and stop until the owner decides.

## 2. One-time setup (admin account, with sudo; ask before each command)

```bash
git clone -b claude/project-thread-mx0cnc https://github.com/Furseven11/GenPOS.git /tmp/genpos-setup
cd /tmp/genpos-setup/deployment/cloud/scripts
```

Read each script before running it and summarise it for the owner (they are short).

1. **`sudo bash 01-create-pos-user.sh`**: installs `uidmap`, `dbus-user-session`, `systemd-container`,
   `slirp4netns` and the rootless Docker extras; creates user `fursevenpos` (locked password, no sudo); `/srv/tindahanmate`
   mode 700; an AppArmor profile so rootless Docker works on Ubuntu 24.04+; a memory/CPU cap for everything `fursevenpos` runs
   (2.5 GB, 2 cores); linger; then installs and starts rootless Docker for `fursevenpos`. Safe to run again.
   - If `docker-ce-rootless-extras` is not found and `dockerd-rootless-setuptool.sh` is missing afterwards, stop and tell
     the owner: Docker on this box may come from Ubuntu's `docker.io` package. Explain the options (install Docker's
     official repository packages, which also updates the existing root Docker, or use Ubuntu's `rootlesskit` +
     `docker.io` tools) and let the owner choose. Don't pick for them, because it affects the existing containers.
2. **`sudo bash 02-lan-firewall.sh 192.168.0.0/24 192.168.1.0/24`**: allows ports 5082 and 5083 from the two office
   subnets only (it refuses anything that isn't a private office range).
3. **Optional, ask the owner first:** `sudo bash 03-hide-processes.sh posadmin`. Ordinary users then see only their
   own processes. It edits `/etc/fstab` (backup made) and restarts `systemd-logind`. The admin user must log out and in
   again to see everything.

4. **Backups to the NAS:** `sudo bash 04-nas-backup-mount.sh //192.168.0.99/LINUXServer/pos` (check the NAS address
   with `findmnt /mnt/nas` first). It installs `cifs-utils` and `age`, asks the owner to type the NAS user and password
   (the owner chose the existing NAS user; let the owner type it, never ask for it in the chat), mounts the folder at
   `/mnt/nas-tm` for `fursevenpos` only (it checks kwatroserv gets Permission denied), and makes the backup key. On a
   server set up with an older copy of the script, run it again: it removes `noperm` from the mount line. Installing
   packages can make Ubuntu's *needrestart* offer to restart services: the scripts suspend that, and if a prompt still
   appears, choose **no restarts** (containerd belongs to the other projects' Docker too). Then run `install.sh` again (section 3): it turns on
   the nightly timer. Tell the owner to copy the private key to a USB stick and a second safe place, then run
   `tm-backup.sh forget-key` (section 4). Don't touch `/mnt/nas` or its fstab line.

Check the separation (show the output to the owner):

```bash
id fursevenpos                                   # no sudo, docker or adm in the groups
sudo ls -ld /srv/tindahanmate              # drwx------ fursevenpos fursevenpos
ls /srv/tindahanmate                       # as kwatroserv: "Permission denied" is the correct answer
sudo machinectl shell fursevenpos@ /bin/bash -lc 'docker info --format "{{.ServerVersion}} rootless={{.SecurityOptions}}"'
ls /mnt/nas-tm                             # as kwatroserv: "Permission denied" (after step 4)
```

## 3. Install the POS cloud (runs as fursevenpos)

```bash
sudo machinectl shell fursevenpos@ /bin/bash -lc 'git clone -b claude/project-thread-mx0cnc https://github.com/Furseven11/GenPOS.git /srv/tindahanmate/app'
sudo machinectl shell fursevenpos@ /bin/bash -lc 'BRANCH=claude/project-thread-mx0cnc bash /srv/tindahanmate/app/deployment/cloud/scripts/install.sh 192.168.1.78'
```

The first build downloads the .NET images and packages and takes several minutes. At the end it prints
`API is up: http://192.168.1.78:5082/api/health` and the portal address. Then check:

```bash
curl -s http://192.168.1.78:5082/api/health          # "isHealthy":true
curl -s http://192.168.1.78:5083/health              # Healthy
sudo machinectl shell fursevenpos@ /bin/bash -lc 'docker ps --format "{{.Names}} {{.Status}}"'   # tm-postgres, tm-api, tm-portal
sudo docker ps --format '{{.Names}}'                 # root Docker: must NOT list any tm-* container
free -h                                              # the AI services still have their memory
```

Tell the owner to keep a safe offline copy of `/srv/tindahanmate/.env` (USB stick in a drawer), because losing the
signing key signs every device out. They copy it themselves; you don't display it.

**Updating later:** run the same `install.sh` line again. It pulls the branch, rebuilds, updates the
tables and restarts; data is kept. Servers installed before Sprint 11: the first update must download the new script
first (`git -C /srv/tindahanmate/app fetch`, `checkout <branch>`, `pull`), then run `install.sh`; otherwise it stops with
"DB_API_PASSWORD … run install.sh" and changes nothing, and running it once more finishes the update.

## 4. Admin commands (as fursevenpos)

Wrap every admin command like this (the owner reads codes and passwords from the terminal):

```bash
sudo machinectl shell fursevenpos@ /bin/bash -lc '/srv/tindahanmate/app/deployment/cloud/scripts/tm-admin.sh <command>'
```

| Purpose | `<command>` |
|---|---|
| Code to link the owner's existing offline business (first device) | `activation-code create --kind link-business --hours 24 --note "Office PC"` |
| The same for a business on a plan (`UNLIMITED` when left out, `PAID`, `TRIAL`) | `activation-code create --kind link-business --plan TRIAL --hours 24 --note "..."` |
| List devices and the business code | `device list` |
| Upload health per device | `sync status` |
| Records the server set aside, with reasons | `sync parked` |
| Try set-aside records again | `sync retry-parked` |
| Block a lost device | `device revoke <device-id> --reason "lost"` |
| Create the owner's portal sign-in (only after a device is linked) | `portal-user create --tenant <BUSINESS-CODE> --email <owner email> --name "<owner name>"` |
| Accounts, trials and plans | `account list`, more in `SIGN-UP.md` |
| Forgotten password / lost phone | `portal-user reset --email <owner email>` |

Backups (same wrapper, but `tm-backup.sh` instead of `tm-admin.sh`):

| Purpose | `tm-backup.sh <command>` |
|---|---|
| Last results, NAS mounted?, key still on the server? | `status` |
| Back up now (also runs every night at 02:30) | `run` |
| Check a fresh dump restores into a throwaway database (also every Sunday) | `verify` |
| Backups on the NAS (14 daily, 12 monthly) | `list` |
| Put back one business's missing records from a backup (ask the owner first) | `restore-account /mnt/nas-tm/daily/<file> --key <path on the USB stick> --business <CODE> --yes` |
| Open a backup with the owner's USB key and test it (first time: before real store data) | `restore-test /mnt/nas-tm/daily/<file> --key <path on the USB stick>` |
| Delete the private key from the server after the owner copied it | `forget-key` (asks the owner to type yes) |
| Put a backup back: **only when the owner asks** | `restore <file> --key <usb key> --yes-replace-live-data` |

Only the owner gets a portal sign-in (owner's decision, Dec 22). Don't create others.

## 5. Help the owner test (Steps 1 and 2)

The full test lists are in `docs/SPRINT-10.md` under **"Step 1 test on the PC and the server"** and **"Step 2 test"**.
The PC-side parts happen on the owner's Windows PC, not on this server; your part is the server side:

0. If linking fails with **404** or "can't connect", the PC app is using the built-in `https://pos.fourseventechnology.com/`:
   `appsettings.local.json` is compiled into the app and works only in a **Debug** build that was rebuilt after the file
   was made (README "Pointing a Debug build at the server"). Nothing to fix on the server.
1. Make a `link-business` activation code; the owner enters it on the PC (Debug build pointed at
   `http://192.168.1.78:5082/`, Settings › Cloud account › Link).
2. Within about 2 minutes `sync status` shows the device with records done and 0 parked.
3. When the owner sells offline and reconnects, `sync status` counts go up by exactly those records.
4. `device list` gives the business code → create the owner's portal user → the owner opens `http://192.168.1.78:5083`
   on a PC or phone on the office Wi-Fi, sets a password and scans the QR code with a free authenticator app.
5. Dashboard numbers match the device's own report for today.

## 6. If something goes wrong

- **Show logs** (no secrets in them): `sudo machinectl shell fursevenpos@ /bin/bash -lc 'docker logs --tail 80 tm-api'`
  (or `tm-portal`, `tm-postgres`).
- **`machinectl` says the user manager is not running**: `sudo loginctl enable-linger fursevenpos`, wait a few seconds, retry.
- **Rootless Docker fails with a user-namespace or AppArmor error**: show the error; the AppArmor profile step of
  `01-create-pos-user.sh` may need the real path of `rootlesskit` (`command -v rootlesskit`). Explain, don't improvise.
- **Port 5082/5083 already in use**: stop and ask the owner; don't move another service.
- **The PC can't reach 5082/5083**: check `sudo ufw status numbered` shows both ports for **both** 192.168.0.0/24 and
  192.168.1.0/24, and that the PC's address is in one of them (`ipconfig` on Windows).
- **Memory**: `systemctl status user-$(id -u fursevenpos).slice` shows the cap; per-container caps are in
  `deployment/cloud/docker-compose.yml`.

When you finish, give the owner a short summary: what ran, the checks and their results, anything that differed from
this file, and what they need to do next on the PC.
