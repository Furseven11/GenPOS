# Sprint 38: items with serial numbers on the owner portal

Third of the four portal tasks the owner approved on Dec 29, 2026 (after docs/SPRINT-36.md and docs/SPRINT-37.md). Reviewed before the last one starts; one live
update when all four are done. Change class: **minor**. No migration, no package. The server needs two new database rights (`db-roles.sql`). One counter fix goes
into the unreleased app 0.41.0; the portal works with the released app too.

## What the owner sees

- **Products**: serial numbers (none, one per unit, one IMEI, two IMEIs), specs and warranty, on Add product, on the product and in the delivery's New product.
- **Receive delivery**: after scanning such an item, each further scan is a serial number of it, until *Done* or the barcode of another product. The quantity
  follows. Wrong IMEIs and repeats are refused at the scan. A phone with two IMEIs takes two scans and is one row. Serials can also be typed, one unit per row.
- **Stock of an item**: which serials are there. *Add* asks for the new ones, *Take out* asks which units go. Units in stock without a serial can be listed.
- **Transfers**: choose or scan the units that go. The receiver unticks what did not arrive. Put back, loss, cancel and take back follow the units.
- **Serial numbers** (menu, Computers & gadgets): every unit in all branches, by serial, item, branch or status, with its history. A wrong one can be taken off
  the list with a reason; the quantity stays.

## Rules

- Units that leave must be named. Only as many may go unnamed as the branch has in stock without a serial.
- Fewer serials than units may be received, as on a counter; the rest can be listed later. More serials than units is refused.
- A serial in stock anywhere in the account is not received again. A sold or removed one may come back.
- A delivery is not cancelled while one of its units was sold or sent since.
- A count sets the quantity only, not the list of serials.
- At most 1,000 serials in one save.

## Limits

- Selling, returns, swaps, claims and warranty stay on the counters.
- A counter that has not synced may have sold a unit the portal still shows. As between two counters, this can't be prevented and shows
  in the unit's history after the sync.
- The product CSV still has no serial, specs or warranty columns.

## How it works

`PortalSerials` holds the rules, `PortalSerialStore` writes. The portal files the counters' own serial entries (`sync.store_events` and
`reporting.serial_entries`) in the same transaction as the stock movement or transfer. Locks are taken in one order: stock, transfer, serials. Counters pull
them like another counter's entries. As in Sprint 37 the branch id stands in for device and user, with the name "Owner portal".

**Counter fix**: when the same goods were received twice and one receipt was taken back, the counter marked the units as gone although the other receipt still
holds them. It now touches only the serials that no other receipt holds (`StockTransfer.SerialsOnlyIn`, used by portal and counter).

Tests: `PortalSerialTests` (rules), `DeviceToCloudTests.PortalSerials` (portal and real tills both ways, with the portal's own database login),
`PortalManagementPagesTests.Serials` (the pages). The pages were used in Chromium at computer and phone size with made-up data and typed scans. Not tried yet
with a real scanner or on a real device.
