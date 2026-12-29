# Sprint 37: stock transfers on the owner portal

Second of the four portal tasks the owner approved on Dec 29, 2026 (docs/SPRINT-36.md is the first). Reviewed before the next starts; one live update when all
four are done. Change class: **minor**. No migration, no package, **no app update**: portal and counters share the transfers of docs/SPRINT-13.md. The server
needs one new database right (`db-roles.sql`).

## What the owner sees

- **Transfers** in the menu (hidden with one branch): every transfer, made here or on a counter, by branch and status, with the value on the way.
- **New transfer**: from, to, note, and items by scanning (scanner or phone camera) or typing. Only items the sending branch has in stock are offered, with
  how much is there. Numbers are `TRF-WEB-000001` and up, one series for the business.
- **One transfer**: sent, received and missing per item, and what happened when. From here the owner can
  - receive all or part, with "the rest is coming" or "that is all";
  - settle what is missing: put back into the sender's stock, or record a loss;
  - cancel a transfer sent from the portal, until it is received;
  - take back a receipt, when the goods were received twice or after a cancel.
- Home, *All reports* and the item's stock history link to the transfer.

## Rules

- Goods leave the sender's stock when sent and enter the other branch's stock when counted. On the way they are in neither.
- **A transfer sent from a counter is cancelled on that counter.** Released apps put the goods back into stock by themselves when they cancel, so a cancel from
  the portal could put them back twice.
- When a counter's upload about the transfer is still being processed, the portal asks to try again in a moment. When a counter of the receiving branch has not
  synced lately, the page says so, because it may have received the goods already.
- A transfer cannot send more than the branch has. A form sent twice is saved once.

## Limits

- Items with serial numbers are sent, received and settled on a counter until the next portal task.
- No drafts on the portal. The slip for the driver is printed on a counter of the sending branch.
- Two people receiving the same goods, one here and one on a counter that is offline, is found when the counter syncs; it shows as "received twice".

## How it works

`PortalTransferHandler` checks, `PortalTransferStore` writes. The portal files the counters' own payloads in `sync.transfer_events` and stock movements through
`reporting.file_stock_movement`, in one transaction, under the same locks as uploads and the counters' cancel (stock first, then the transfer). The state is
worked out from the events, as everywhere. A payload needs a device and a user: the portal has neither, so it uses the **branch id** for both and the name
"Owner portal"; the movement rows have no device or user. Where the sending device equals the sending branch, the transfer was made on the portal.
Counters are woken with `tm_portal_changes`. `tm_portal` may insert transfer events, never change or delete them.

Tests: `DeviceToCloudTests.PortalTransfers` (portal and real tills both ways, refusals, two people at once), `PortalManagementPagesTests.Transfers` (the pages,
with the portal's own database login). The pages were used in Chromium at computer and phone size with made-up data. Not tried yet on a real device.
