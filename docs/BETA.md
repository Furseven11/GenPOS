# Beta: test every update before it goes live

The Beta app is a second app, installed next to the live one. It is built from the same code, so what you test is what
goes live, but it shares no data with it.

| | Live | Beta |
|---|---|---|
| Name and icon | TindahanMate POS, blue | TindahanMate Beta, with an orange BETA band |
| Android id | `com.universalpos.app` | `com.universalpos.app.beta` |
| Records on the device | its own | its own, a different folder and key |
| Server | `pos.fourseventechnology.com` | `pos-beta.fourseventechnology.com`, its own database |
| Updates | its own list | its own list |
| On every screen and every print | nothing extra | an orange BETA line, "BETA TEST, NOT VALID" on paper |

**Never sell to a real customer in the Beta app.** It can't be registered with BIR, and COMPLIANCE-PH.md allows no training
mode in a business build. That is why testing has its own app and is not a switch in the live one.

## 1. Build and install the Beta app

On the PC you build from (the same release key as the live app):

```powershell
cd "C:\TindaMate POS"
git fetch origin
git checkout claude/project-thread-coii70
git pull
.\build\release\Publish-Release.ps1 -Beta -Notes "First Beta"
```

It makes two files in `artifacts\updates-beta`:

- `TindahanMateBeta-<version>-android.apk`: copy it to the phone and open it.
- `TindahanMateBeta-Setup-<version>-win-x64.exe`: run it on a PC. Windows warns because it is not signed: *More info* › *Run anyway*.

The live app stays installed and keeps its records. The Beta app works without internet, so you can start testing before the
Beta server exists.

## 2. The sample store

On its first screen, tap **Fill with a sample store**. It takes under a minute on a PC; a phone may
need a few minutes. Keep the app open.
If it is stopped halfway, the app is simply empty again: open it and tap the button again.

| What | How much |
|---|---|
| Products | 440: 402 sari-sari, rice, agrivet and household items, 12 phone and computer accessories, 14 carinderia dishes, 12 fast food and café items |
| Stock | Opening stock, deliveries and sales. Some items are low and some are out, so the warnings show |
| Packs | Sacks, cases, boxes, trays and packs with their own prices |
| Customers | 45, with limits and terms. More than 15 have utang, some of it overdue |
| Suppliers | With deliveries, payables, payments and 2 open purchase orders |
| Sales | 30 days, each with a shift and a Z-reading, one void and one return |
| Expenses | Rent, electricity, wages and others |

All names, phone numbers and prices are made up.

Sign in as `owner`, `manager` or `cashier`. The PIN of all three is `246810`; the password of `owner` is `beta-sample-store`.

To start over: on Android, *Settings › Apps › TindahanMate Beta › Storage › Clear storage*. **Read the name first: it must say Beta.**

## 3. The Beta server (needed only to test sync, the portal and updates)

It runs on the same machine as the live server, as separate containers with their own database, keys and network. It opens no
port on the office network, and it changes nothing of the live server or of KwatroServ. No restart is needed. It uses up to
about 1.8 GB of memory; `tm-beta.sh stop` gives that back when you are not testing.

**Step A. Install it.** Sign in to the server as `posadmin`, then:

```bash
sudo docker ps --format '{{.Names}}  {{.Status}}'     # KwatroServ before
free -h                                               # at least 3 GB under "available"
sudo machinectl shell fursevenpos@                    # from here as fursevenpos
docker ps --format '{{.Names}}  {{.Status}}'          # the live POS before
git clone https://github.com/Furseven11/GenPOS.git /srv/tindahanmate/beta/app
git -C /srv/tindahanmate/beta/app checkout claude/project-thread-coii70
BRANCH=claude/project-thread-coii70 bash /srv/tindahanmate/beta/app/deployment/cloud/scripts/tm-beta.sh install
```

It ends with "API answers." and "Portal answers.". Run both `docker ps` lines again: the live containers must show the same
"Up" time as before, plus some minutes.

**Step B. Give it its address.** In Cloudflare, make a **second** tunnel, as you did for the live one:

1. *Networking › Tunnels › Create a tunnel*, name `tindahanmate-beta`. Copy only the long token.
2. Public hostname: subdomain `pos-beta`, domain `fourseventechnology.com`, type **HTTP**, address `tm-edge:8080`.
3. On the server, as fursevenpos: `bash /srv/tindahanmate/beta/app/deployment/cloud/scripts/tm-beta.sh token`, then paste the
   token. It is not shown while you paste. The script refuses the live server's token.
4. After a minute `https://pos-beta.fourseventechnology.com/api/health` shows `Healthy`.

Do not use the live tunnel for this, and never send the token in a chat or screenshot.

**Step C. Link the Beta app and open the Beta portal** (as fursevenpos):

```bash
BETA=/srv/tindahanmate/beta/app/deployment/cloud/scripts/tm-beta.sh
bash $BETA admin activation-code create --kind link-business --hours 24 --note "Beta phone"
```

In the Beta app, signed in as `owner`: *Settings › Cloud account*, type the code and the password `beta-sample-store`. The
whole month uploads. Then make your sign-in for the Beta portal:

```bash
bash $BETA admin account list          # shows the business code, BETA-...
bash $BETA admin portal-user create --tenant BETA-XXXXXX --email you@example.com --name "Your name"
```

To test a second device in the same store, use *Link to account* on its first screen with a code for that store
(`--kind join-branch --tenant BETA-XXXXXX --branch MAIN`). Do not fill it with a second sample store.

| Command (`bash $BETA ...`) | What it does |
|---|---|
| `status` | What runs, and does it answer |
| `logs api` | The last lines of a part (`api`, `portal`, `provider`, `postgres`, `edge`, `tunnel`) |
| `stop`, `start` | Switch the Beta server off or on; its data stays |
| `reset` | Delete everything on the Beta server; asks first |
| `install` | Update it to `BRANCH` |

It has no nightly backup and no alerts, on purpose. Its provider portal answers on `127.0.0.1:5184` on the server; the SSH
rule there allows only the live one (5084), so opening it from a PC needs that rule changed first.

## 4. From now on: Beta first, then live

1. **Beta:** raise the version and send it to the Beta devices.
   ```powershell
   .\build\release\Publish-Release.ps1 -Beta -Version 0.31.0 -Notes "What is new" -SendTo posadmin@192.168.1.78
   ```
   Server changes too: `BRANCH=<branch> bash $BETA install`.
2. **Test** in the Beta app with the list below. A problem found? It is fixed and goes to Beta again with the next number.
3. **Live:** from the same commit, without `-Beta` and without `-Version`:
   ```powershell
   .\build\release\Publish-Release.ps1 -Notes "What is new" -SendTo posadmin@192.168.1.78
   ```
   It asks before it sends, and reminds you when this version was never in Beta. `-NoUpload` still only makes the files.

## 5. Test list

- [ ] Both apps are on the phone; the icons differ, and the live app still has its own records.
- [ ] Every Beta screen shows the orange line. A printed receipt says BETA TEST at the top and bottom.
- [ ] Sell: scan or search, pack prices, cash, utang, e-wallet; print; void; return.
- [ ] Stock: a low item, an out-of-stock item, receive a delivery, count, adjust.
- [ ] Customers: open one with utang, take a payment, print the statement.
- [ ] Close the shift, X- and Z-reading; Reports for last month.
- [ ] Turn the internet off, sell, turn it on: the sale reaches the Beta portal (needs part 3).
- [ ] The live portal shows none of it.
