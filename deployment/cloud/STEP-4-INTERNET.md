# Step 4: open the POS server to your stores over the internet

This puts the server at **https://pos.fourseventechnology.com** (`/api` for the tills, `/` for your portal, `/updates`
for app updates) through a free **Cloudflare Tunnel**. Nothing is opened on the router, and the shared Caddy of the
other projects is not touched: the POS has its own small front (`tm-edge`) inside its own Docker, and `tm-tunnel`
(cloudflared) connects out to Cloudflare. Cloudflare provides HTTPS and the certificate.

You (or the server's Claude Code, with your OK per step) do these steps. Claude in the project never logs into
Cloudflare, Hostinger, the router or the server. Never paste the tunnel token, passwords or keys into a chat or a screenshot.

**Before real store data goes up**, also do the checks in "Before real data" at the end.

## What changes for your other sites and email

Moving the domain's DNS to Cloudflare (free plan) changes **who answers DNS**, not where your sites live. Your Hostinger
websites and the Hostinger mailbox keep working as long as every record is copied over (step 1). Keep them **DNS only**
(grey cloud) so they behave exactly as today. Only `pos` changes: it moves from the Hostinger subdomain to your server.

## 0. Save the update files first

The app checks `https://pos.fourseventechnology.com/updates/manifest.json`. After step 4 that address is served by your
server, so the files must be there first.

1. Hostinger › Websites › the `pos` site › File Manager › `public_html/pos/updates` › select all › Download (zip).
2. Unzip on your PC. You should see `manifest.json` and the installer/APK files.
3. Copy them to the server (from the PC, PowerShell):
   `scp -r .\updates posadmin@192.168.1.78:/tmp/tm-updates`
4. On the server, as `posadmin`:
   ```bash
   sudo install -d -m 755 -o fursevenpos -g fursevenpos /srv/tindahanmate/updates
   sudo cp -r /tmp/tm-updates/. /srv/tindahanmate/updates/
   sudo chown -R fursevenpos:fursevenpos /srv/tindahanmate/updates && sudo chmod -R a+rX /srv/tindahanmate/updates
   rm -rf /tmp/tm-updates
   ```
From now on, a new release is uploaded to `/srv/tindahanmate/updates` the same way (installers first, `manifest.json` last).
The portal page **Install the app** then offers the new version by itself; no restart is needed.

## 1. Cloudflare account and the domain (about 15 minutes, then waiting)

1. Sign up free at dash.cloudflare.com. Turn on two-step sign-in (Profile › Authentication).
2. *Add a domain* › `fourseventechnology.com` › **Free** plan. Cloudflare reads your current DNS records.
3. Open Hostinger › Domains › fourseventechnology.com › **DNS / Nameservers** and compare its record list with
   Cloudflare's, line by line. Add anything missing in Cloudflare. Check especially:
   - `MX` records (mail), `TXT` for SPF (`v=spf1 …`), DKIM (`hostingermail…._domainkey` or similar) and DMARC,
   - `CNAME`s like `autodiscover`, `autoconfig`, `www`, and the `A` records of your websites.
4. In Cloudflare, set **every** record to **DNS only** (grey cloud). Delete the `pos` record if one was imported
   (step 3 makes a new one).
5. Hostinger › Domains › Nameservers › *Change nameservers* › paste the two Cloudflare nameservers it shows you.
6. Wait for the e-mail "fourseventechnology.com is now active on Cloudflare" (minutes, sometimes up to 24 hours).
   Then open your websites and send yourself an e-mail at `possupport@` to check that nothing changed.

If anything breaks: put Hostinger's own nameservers back in step 5; everything returns as it was.

## 2. Create the tunnel

1. Cloudflare › **Zero Trust** (free, choose the Free plan; it may ask for a card only to verify, and charges nothing
   on Free; skip it if it insists on payment and tell us).
2. Networks › **Tunnels** › *Create a tunnel* › **Cloudflared** › name `tindahanmate` › environment **Docker**.
3. It shows `docker run cloudflare/cloudflared:latest tunnel … run --token eyJ…`. Copy **only the long token** after
   `--token`. Don't run that command.
4. *Next* › **Public hostname**: subdomain `pos`, domain `fourseventechnology.com`, path empty,
   service type **HTTP**, URL **`tm-edge:8080`** › Save. Cloudflare makes the `pos` record itself (orange cloud).

5. For customers' QR orders (docs/SPRINT-48.md), later: a second public hostname, subdomain `order`, same domain, no path, **HTTP**, `tm-edge:8080`, and
   `ORDER_HOST=order.fourseventechnology.com` in `.env`. tm-edge gives that name only the ordering pages.

## 3. Turn it on on the server (as fursevenpos)

```bash
sudo machinectl shell fursevenpos@        # from posadmin
nano /srv/tindahanmate/.env               # set the two lines below, save
#   CLOUDFLARE_TUNNEL_TOKEN=<the token from step 2>
#   PORTAL_REQUIRE_HTTPS=true
BRANCH=claude/project-thread-mx0cnc bash /srv/tindahanmate/app/deployment/cloud/scripts/install.sh
docker ps --format '{{.Names}} {{.Status}}' | grep tm-
```
You should see `tm-edge` and `tm-tunnel` running, and the tunnel shows **Healthy** in Cloudflare.

## 4. Check

- `https://pos.fourseventechnology.com/api/health` shows `Healthy`.
- `https://pos.fourseventechnology.com/updates/manifest.json` shows the manifest.
- `https://pos.fourseventechnology.com/` opens the portal sign-in; sign in with your authenticator code.
  (With `PORTAL_REQUIRE_HTTPS=true`, the LAN address `http://192.168.1.78:5083` no longer signs in; use the https one.)
- On the PC's Debug build, remove the `ApiBaseUrl` line from `appsettings.local.json` (or set it to
  `https://pos.fourseventechnology.com/`), rebuild, and press Sync now. Release builds already use this address.
- In the app: Settings › *Check for updates now* still says "Up to date".

## 5. Optional, recommended

- **Hide the portal from everyone but you** (Cloudflare Access, free up to 50 people): Zero Trust › Access ›
  Applications › *Add* › Self-hosted:
  1. `TindahanMate portal`, domain `pos.fourseventechnology.com`, no path. Policy *Allow*, include *Emails*: your e-mail.
  2. `TindahanMate tills`, domain `pos.fourseventechnology.com`, path `api`. Policy action **Bypass**, include *Everyone*.
  3. `TindahanMate updates`, same domain, path `updates`. Policy **Bypass**, *Everyone*.
  Apps 2 and 3 are required, or the tills can't sync or update. The portal still asks its own password and code after.
- **Sign in with Google** on the portal: in Google Cloud Console add the redirect URI
  `https://pos.fourseventechnology.com/signin-google` (README "Sign in with Google").
- **Close the LAN ports** once every till uses the https address: set `LAN_BIND=127.0.0.1` in `.env` and run install.sh.

## 6. Offsite backup copy (optional, free, default weekly)

The nightly backup already goes to the NAS. This adds a weekly copy outside the building (fire, theft), already
encrypted, to your Google Drive with the free `rclone`:
1. As `posadmin`: `sudo apt-get install -y rclone`
2. As fursevenpos: `rclone config` › `n` (new) › name `gdrive` › storage `drive` › leave client id/secret empty ›
   scope **`drive.file`** › "Use web browser?" **n** › it prints a command `rclone authorize "drive" "…"`: run that on your
   PC (install rclone for Windows from rclone.org, free), sign in with Google, paste the result back.
3. Add to `.env`: `TM_OFFSITE=gdrive:TindahanMate-backups`, run install.sh again, then test:
   `/srv/tindahanmate/app/deployment/cloud/scripts/tm-backup.sh offsite`. The newest 8 copies are kept there.

## 7. UPS safe shutdown

With the UPS's USB cable plugged into the server, as `posadmin`:
`sudo bash /srv/tindahanmate/app/deployment/cloud/scripts/05-ups-nut.sh`
It shows what the UPS reports and shuts the whole server down cleanly on low battery. In the BIOS set
*Restore on AC power loss* = **Power On**. Test outside business hours by unplugging the UPS from the wall and running
`upsc ups@localhost ups.status` (it should change from `OL` to `OB`). Put the router and the NAS on the UPS too.

## Before real data

- A restore test from a NAS backup with your USB key: `tm-backup.sh restore-test <file> --key <usb key>`; write the
  date and result in `docs/ops/restore-log.md`.
- Remove `kwatroserv` from the `sudo`, `adm` and `lxd` groups (only `posadmin` administers the server).
- Make the GitHub repository **private**, then give the server a read-only deploy key (we'll prepare the steps).
- Reboot the server once for the pending kernel update, and reserve 192.168.1.78 in the router's DHCP list.
- The portal's dashboard shows a warning when a nightly backup fails or is late.
