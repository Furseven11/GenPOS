# Sprint 45: transfer or reset a device

The owner asked on Dec 30, 2026 to use a device in another account (theirs was set up offline and could not join) and for a reset, both for the owner only.
Change class: **minor** (to be confirmed, see COMPLIANCE-PH.md). No migration, no new package. Needs the server update **and** app 0.46.0, server first.

## What the owner does

*App settings > Transfer or reset this device*. Before either: close the shift, finish held sales and open orders, save a backup file, go online.

| | Transfer | Reset |
|---|---|---|
| Types | A counter code from the portal of the place it goes to, and this device's owner password | This device's owner password |
| Works from | Another branch of the business, another account, or a business that was only offline | The same |
| Afterwards | A new counter in the new place; the owner sets a PIN there | The first screen, like a new device |

The app shows from where to where, and what stays behind, and asks once more before anything changes.

## Rules

- **Only an owner** (the owner role, not just the right to link the business) with the owner password of the device. Checked in `LeaveDeviceHandler`.
- The device never carries records along. It starts with an empty database and a new device id, so two clients' records can't mix. The old database is
  renamed `universalpos.db.moved-<time>.kept` and never cleaned up.
- A connected device uploads everything first; it can't leave while something waits. A device that is offline-only, blocked or signed out can leave, and the
  app says how many changes were never uploaded. Then the backup file must be less than 24 hours old. Without that, it must be newer than the last receipt.
- The new place is checked **before** the device leaves: code valid, branch open, account not suspended, room in the plan. Within one business the plan isn't
  checked, because one counter closes and one opens.
- **BIR**: a device with a complete registration can't be reset or go to another account. Its registration must be cleared first, so accumulated totals and
  receipt numbers don't restart on a registered terminal. Question for the tax practitioner: what the BIR wants to see before a registration is cleared.
- The old account sees *Moved* ("moved to another account") or *Reset*. It is not told which account the device went to.
- When the old account can't be told (the sign-in has expired), the app says that the portal still lists the device and that the owner should block it there.
- A device whose data went to another device with a move file can now be reset or transferred; before, it stayed read-only.

## Server

| Call | Who | What |
|---|---|---|
| `POST /api/devices/code` | Anyone who holds a code; same limit per address as enrolment | Business, branch, and whether there is room. Uses nothing up. Tells no more than joining would |
| `POST /api/devices/leave` | The signed-in device, for itself only | Ends its credential and tokens |
| `POST /api/devices/move` | As in Sprint 30 | Still used inside one business, also by older apps |

Tests: `DeviceToCloudTests.Leave`, `DeviceToCloudTests.Move`.
