# Sprint 51: expiration dates

The owner, Jan 2, 2027: "we dont have expiration date?" There were none: only "Expired" as a reason in *Correct stock*. The owner saw drawings and chose
**"Build it, cashier checks the pack"**.

App **0.52.0 (63)**, on top of docs/SPRINT-50.md. Change class: **minor** (stock only; totals, tax, receipts, series and readings work as before). Migration
`S51_ExpiryDates` in SQLite and PostgreSQL; both only add. No new package. **Update the server before the app.**

Why it matters: RA 9711 forbids selling food, medicine and cosmetics past their expiration date.

## What the owner sees

| Where | What |
|---|---|
| Receive delivery, opening stock (app and portal), Add stock (app) | **Expires (optional)** on each line. The same item with two dates is two lines. A date that is not in the future is refused |
| Stock › Expiring soon (app and portal) | What has expired or expires within 30 days, oldest first: "Expired", "13 days left". The number of days is set per branch |
| Take out (of stock) | Asks how many were found. They leave the stock as an adjustment with the reason Expired. With 0 only the date goes off the list |
| The item's own page | All its dates, and how many have no date yet. Add a date to stock that is there already (also one that has passed), remove a wrong date |
| Home (app) | "Expired goods" and "Expiring soon" under what needs attention |
| Sell | "Check the date": 3 PC that expired on Jan 1, 2027 may still be on the shelf. *Not expired, add to sale* or *Expired, don't sell it* |

Goods with serial numbers (Computers & gadgets) have no dates.

## Rules

- A barcode does not hold the date, and nobody scans which pack is sold. So what is left of a date is an **estimate** (`ExpiryEstimate`): goods without a date are
  counted as sold first, then the oldest date. What was left on the day a date passed stays on the list until somebody looks at the shelf and takes it out; later
  sales are counted from the good ones, because the cashier looked.
- The list says so, and *Take out* asks for the number that was really found.
- *Sell* asks once for each item and sale, for a scan and for a tap. While the question is open, scans are ignored. When the look-up fails, selling goes on.
- The last day on the pack may still be sold. "Today" is the day in the branch's time zone.
- *Correct stock*, Take out, with the reason Expired takes from the oldest passed date first. Cancelling a delivery takes its dates along.
- Seeing the dates needs `inventory.view`; changing them `inventory.adjust`. The question while selling needs neither.

## How it works

- `StockExpiry` is one dated quantity of one item in one service of one branch. It is made once and closed once; its quantity never changes. Closing wins everywhere, so
  devices cannot disagree.
- Counters send `inventory.expiry.saved` (the whole record) and `inventory.expiry_warning.set`. They get the dates of the others in the stock list (`StockPullResponse.Expiries`,
  `ExpiryDays`), in the same order as the stock movements. An older app skips both. After its update it reads the stock list once more.
- A date whose product has not arrived yet waits, like a stock movement does.

## Limits

- Goods moved to another branch or service, and a sack that is opened into kilos, lose their date. Add it again on the item's page there.
- *Add product* on the portal has no date for the opening stock: add it on the item's page.
- On the portal's Logs page the app's changes of dates are shown with the item, not with the quantity that was left.

Tests: `ExpiryEstimateTests`, `ExpiryTests`, `DeviceToCloudTests.Expiries` (two counters, real API and PostgreSQL), `PortalManagementPagesTests.Expiries`.
The screens were drawn with made-up data at computer, Z108 and phone size. Not tried on a real device.

Update check (Jan 2, 2027): a server database and two counters filled by the 0.47.0 code (c77e5b6), one sale still waiting, were opened by this version. Migrations
and rights ran straight through, the old sales and stock were unchanged, the waiting sale was sent, and a delivery with a date reached both counters.
So live can go from 0.47.0 to 0.52.0 in one install.
