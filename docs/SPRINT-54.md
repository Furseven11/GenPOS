# Sprint 54: Delivery report

The owner, Jan 2, 2027: "Delivery Report?", then "Build it as drawn" on the drawing of it. It is a report of **goods received from suppliers**.

App **0.54.0 (65)**, on top of docs/SPRINT-53.md. Change class: **minor** (a report; totals, tax, series and readings work as before). Migration `S54_Deliveries` on the server and
on the device, both only add. No new package. **Update the server before the app, and run `deployment/cloud/db-roles.sql` again in that update.**

## What the owner sees

| Where | What |
|---|---|
| Owner portal, in every service after *Receive delivery*, and under *Whole business* | Dates, branch, supplier, paid or not, search by item or number; totals; a table; an Excel (CSV) file with one line per item |
| A double click on a delivery | Its items, costs and expiration dates, paid and still to pay, *Print*, *Record a payment* |
| App: *Reports*, card *Delivery report* | The same for this branch. A table on a PC, cards on phones and the Z108. CSV, printing of the list and of one delivery |

## Rules

- All deliveries of the branch are there: from every counter and from the portal. The app shows its own branch only.
- Cancelled deliveries are not counted. On the portal the page of one still opens and says so.
- Payments are made to a supplier, not for a delivery. They clear the **oldest delivery first**, as *Suppliers* has always done. So one account can pay a delivery of another service.
- *Paid*, *Partly paid*, *Not paid*. *Not recorded* when the supplier was typed or left out on a counter: then nobody wrote down whether it was paid. A delivery entered on the portal
  as paid in full counts as paid.
- On a counter, people who may not see costs get suppliers, items and quantities only. The report needs `reports.view`, the file `reports.export`.
- A service shows the deliveries that went into its own stock.

## How it works

- The server keeps the heading of each delivery in `reporting.deliveries` (docs/DATABASE.md). It is filed with the upload of the delivery, and settled again after each line in the
  supplier's account.
- It goes down to the counters in the stock list they already ask for (`StockPullResponse.Deliveries`), in the same order. An older app leaves it out.
- A counter adds what it did itself and the server doesn't have yet: a delivery or payment of a minute ago counts at once, also with no internet. A counter that was never linked
  works it all out from its own records. `DeliveryDebts` (Application) and `reporting.settle_deliveries` follow the same rule; `DeviceToCloudTests.Deliveries` compares them.
- The provider's support visit doesn't read the new table.

## Known limits

- Without internet, a counter knows of other counters' deliveries and payments only up to its last sync.
- A payment taken back with no internet gives its amount back to the newest deliveries first, until the next sync settles it exactly.
- Not tried on a real Z108, phone or printer.

## Update check

Two test counters and a test server: the deliveries the migration finds in old uploads are the same, field by field, as the ones filed while they were uploaded.
