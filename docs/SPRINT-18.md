# Sprint 18: the 20 things that keep an app from breaking

On Dec 23, 2026 the owner sent a short video as a reference: "20 things to have Claude add so your app doesn't break". It was read from its
pictures, without the sound. The whole system was checked against it: the app, the Cloud API, both portals and the server.
App 0.29.0 (32). No migration, no change to records, totals, numbering or tax.

## 1. The list

| # | In the video | Here |
|---|---|---|
| 1 | Input validation on every field | Was there for forms. **Fixed:** a cut or changed address, and a record with a damaged character, caused a server error. Such a record also stopped every upload after it |
| 2 | Errors people can read | **Fixed:** an old form gave a blank page, other refusals said "Page not found". The app says when a Wi-Fi wants you to sign in first |
| 3 | Rate limits | Was there for sign-in and devices. **New:** also for reading pages, the public health address and the licence |
| 4 | Timeouts on outside calls | Was there (5 to 60 seconds) |
| 5 | Retries | Was there: uploads after 30 seconds up to 30 minutes, emails too |
| 6 | Loading states | Was there in the app. **New:** a thin bar on top of both portals while a page or form is on its way |
| 7 | Empty states | Was there |
| 8 | A real 404 page | **Fixed:** an unknown address asked strangers to sign in. **New:** pages for a missing download and while the portal restarts |
| 9 | Database backups | Was there: every night, encrypted, to the NAS |
| 10 | A tested restore | Was there: every Sunday by itself, and with the owner's USB key on Dec 23, 2026 |
| 11 | Secrets in .env | Was there, readable by one account only |
| 12 | Dev and live databases apart | **Open, the owner decides** (§4) |
| 13 | Logs you can search | **New:** `tm-logs.sh`, 30 days. Before, every update deleted the logs |
| 14 | Uptime alerts | **New:** `tm-watch.sh` emails you. Needs the mailbox password, and one free check from outside (§3) |
| 15 | Error tracking | Server errors since Sprint 17. **New:** errors inside the app, on *Problems* |
| 16 | Upload size limits | Was there for photos, import files and devices. **New:** portal forms take 1 MB at most |
| 17 | Double-click proof | Was there in the app. **New:** portal forms are sent once, and *Extend* can't add the days twice |
| 18 | Sessions expire | Provider portal after 30 minutes, app locks itself. Owner portal after 8 hours without use (`Portal:SessionHours`); not changed |
| 19 | Tested on a real phone | Pages were checked at phone size in a browser. **The real phone is the owner's test** (§5) |
| 20 | Someone who tries to break it | **New:** tests that send nonsense to every form, address and device request (`*BreakItTests`) |

## 2. App errors on the Problems page

The app writes down where in the program an error happened and which kind it was, for example `SaveSaleHandler.HandleAsync, app 0.29.0,
NullReferenceException`, and sends it after its next good upload. **Never the text of the error**, a record or anything typed: the device leaves
it out and the server refuses a report that has more than names of code. At most 20 wait on a device. They need app 0.29.0 and this server.

## 3. Alerts

`tm-watch.sh` checks every 5 minutes: database, API, both portals, the internet address, disk space, and whether last night's backup worked. After
two bad checks in a row it sends one email, again after 24 hours if nothing changed, and one when it works again.

1. In `/srv/tindahanmate/.env` fill `SMTP_PASSWORD='...'` (the mailbox possupport@) and `ALERT_EMAIL=` (where you read mail).
2. `tm-watch.sh test-mail`, and look in your inbox.

A server that is off can't email. Use one free check from outside as well, for example UptimeRobot (free plan): a new *HTTP(s)* monitor on
`https://pos.fourseventechnology.com/api/health`. It tells you by email or in its phone app.

## 4. Open: a separate test copy

There is one server and one database, and a Debug build of the app talks to it unless `appsettings.local.json` says otherwise. That is fine while
it holds test data only. Before the first real client: a second copy of the database, API and portal on the same server, with its own address.

## 5. Test checklist

Install the server first (`deployment/cloud/README.md`), then the app.

1. `tm-watch.sh status`: every line says *fine*.
2. Open `https://pos.fourseventechnology.com/nope` without signing in: *Page not found*.
3. On your phone: sign in to the owner portal and go through Dashboard, Sales, Reports, Devices. Nothing is cut off, and the bar shows on slow pages.
4. Leave the sign-in page open, sign out in another tab, then send it: it says the page was open too long, not a blank page.
5. Provider portal, a test client: press *Extend* twice quickly. The days are added once.
6. `tm-logs.sh --all --since 10m` shows what you just did.
7. With the mailbox filled in: stop the portal (`docker stop tm-portal`), wait 11 minutes, an email comes. Start it (`docker start tm-portal`), another one comes.
8. App 0.29.0 on a test device: sell, print and upload as usual. *Problems › App errors* stays empty.
9. Try to break it: letters in number fields, very long names, Back in the middle of a sale, double taps on Pay.
