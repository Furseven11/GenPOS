# Sprint 35: logs of each device on the owner portal

The owner asked on Dec 29, 2026: "Logs Module owner can see logs of each devices". Change class: **minor**. App **0.40.0 (51)**, server migration
`S35_DeviceLog`, no new package.

## What the owner sees

- **Logs**, in the menu under Branches, and *See its logs* on a counter's page. One line per event: time, what happened, details, who, counter.
- Filters: period, branch, counter, kind (sign-ins and approvals, sales, cash, stock, products and prices, staff and settings, sync and app), person, and a
  search. Pages of 100.
- A date picker next to the periods opens any one day, however old. Nothing deletes the logs on the server.
- **To check** keeps only what deserves a look: voids, refunds, failed sign-ins, a drawer opened without a sale, a short or over count, app errors.
- A counter with an app older than 0.40.0 shows its sales only; the page says so by name.

## How it works

- The device already keeps an append-only, hash-chained audit trail. After a complete sync `DeviceLogRunner` sends what is new, in signed batches of 200 (at
  most 10 per sync), to `POST /api/sync/logs`. The first time it goes back 90 days. Completed sales are left out, because the server has them.
- A failed log upload never stops selling or the sync of sales; it is tried again with the next sync.
- Only the names in `DeviceLogFacts.Known` leave the device: document numbers, amounts, reasons, names of things. Customers' phone numbers, reference
  numbers of e-wallet services, addresses, passwords and whole settings stay on the device. The server checks the list again.
- The server files a line once (by its id), takes account, branch and device from the signed-in device, and can't change a line afterwards.
- The page is a copy to read. The legal audit trail and e-journal stay on the device.
- New on the device: `sync.back_online` (after 15 minutes or more without the server) and `app.updated`.

## Install order

1. Server: backup, then the usual install, which runs the migration and `db-roles.sql`.
2. App 0.40.0 on each counter. An older app keeps working with the new server.

## Owner's test on live

1. Open *Logs*: today's sales of all counters are there.
2. On an updated counter: sign in with a wrong PIN once, then open a shift and change a price. After the next sync (about 2 minutes) all three are in the list.
3. Tap *To check*: the wrong PIN is there, the price change is not.
4. Pick an older date in the calendar next to *Last month*: that day opens, with its sales.
5. Turn the internet off for 20 minutes, then on: *Back online* shows with the time it was last connected.

Tests: `DeviceToCloudTests.Logs`, `PortalManagementPagesTests.Logs`. The page was looked at in Chromium at computer and phone size with made-up data. Not
tried yet on a real device.
