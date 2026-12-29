# Sprint 30: move a device to another branch

The owner asked on Dec 29, 2026 whether they can decide which store a device belongs to, and said yes to building the move. For a new device that was
already possible (Counters, choose the branch, Make a code). This sprint moves a device that is in use.
Change class: **minor** (to be confirmed, see COMPLIANCE-PH.md). No migration, no new package. Needs the server update **and** app 0.37.0.

## What the owner does

1. On the portal: Counters, the device, **Move to another branch**, choose the branch, *Make a code to move it*. Nothing changes yet.
2. On the device: close the shift and save a backup file.
3. On the device: Settings, **Cloud account**, *Move this device to another branch*: the code and the owner password.

The device then uploads everything, leaves the old branch, and is set up as a new counter in the other one.

## Rules

- A moved device is a **new counter**: its own invoice, void and return series, Z-counter and grand total, starting from new. It never continues the old
  branch's numbers, and it needs its own PTU and MIN.
- The old counter is closed on the server ("Moved" on the portal). Its sales, readings and stock stay with the old branch.
- The app refuses to move when a shift is open, a sale is held, an order is open, the backup file is older than the last journal entry, or anything can't
  be uploaded. The code must be for another active branch of the same business.
- The old database is **never deleted**. It is renamed to `universalpos.db.moved-<time>.kept`, with the same key, and automatic clean-up skips it.
- The server takes the business and the device from the device's own access token, never from what is typed (`POST /api/devices/move`).
- A move doesn't need free room in the plan: one counter closes and one opens.

## Product pictures (owner's rule, Dec 29, 2026)

Pictures stay on the devices, so that they never fill the server. They are not part of the sync, the server doesn't store them, and a move doesn't carry
them: products come from the server without pictures, and the owner adds pictures again on the moved device. The internet QR menu passes a picture
through the server's memory (at most 32 MB in all) and writes nothing to disk. The backup file the owner saves does hold pictures; it goes to the device or a USB stick.

Tests: `DeviceToCloudTests.Move`, `PortalManagementPagesTests.Moving`, `PortalFrameTests`.
