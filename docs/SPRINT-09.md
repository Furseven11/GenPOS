# Sprint 09 — One-file backup, restore and transfer between devices (offline)

Goal: move or recover **everything** from one device to another with **one file** and **no internet**, without two
devices ever using the same invoice series, and let another business take only the product list from a file.

Asked for by the owner on Dec 17, 2026 ("recover/transfer all data from 1 device to another but no internet … in just 1
upload/attach file"), with two follow-ups: transactions of device 1 and device 2 must never merge, and a file may be
restored into a **different account**, adding products that are not there yet and **never overwriting** existing ones.
Approved the same day ("proceed on sprint 09") with the three restore modes and the automatic daily backup.
App 0.16.0 (16). Permissions catalogue v11. **No database migration** and **no new package**.

## What the owner gets

Settings › **Backup, restore and move to another device** (also on the first-run screen: *Restore from a backup file*).

| Action | What it does | This device afterwards |
|---|---|---|
| **Save backup file** | Everything on this device in one `.tmbak` file, locked with a passphrase | Keeps working |
| **Make move file** | Same content, for a new or replacement device. Shift must be closed | **Read-only** at once (view/export only) |
| **Automatic daily backup** | Once a day while the app is used, kept 7 days on the device (Windows: `Documents\TindahanMate Backups`; Android: `Android/data/com.universalpos.app/files/Backups`) | Keeps working |

Every file is also saved in that folder, and the system save dialog offers a USB stick, Downloads, Drive, Bluetooth or
Nearby Share. Restoring: choose the file, type its passphrase, then one of:

1. **Restore everything (same terminal)** — sales, stock, utang, cash, readings, e-journal, users and PINs, settings,
   photos; the device continues the same invoice/void/return series, grand total and Z-counter. Allowed on a new
   device, or on the same device when it has issued no numbers after the backup.
2. **Copy products, customers and users (new terminal)** — products, prices, photos, customers, suppliers, users,
   roles, settings and SC/PWD beneficiaries of the same business. The device gets a **new terminal id** and its own
   series from 1; no sales, stock quantities (reorder levels stay), balances, cash, readings, e-journal or audit
   trail come across. Only on a device that is not set up yet. A move file can't be copied this way.
3. **Import products into this business** — any business, including another account. Products are matched by
   **barcode, then SKU, then name**; matches are **left exactly as they are** (name, price, cost, photo); the rest
   are added with their photos, missing categories, brands and units. Nothing else crosses: no sales, stock
   quantities, utang, users or numbers. Importing the same file twice adds nothing.

## Rules that keep the BIR series safe

- A terminal's series can only continue on **one** device: a move file locks the old device the moment it is made;
  "restore everything" refuses another business, refuses a device that already issued its own numbers, and refuses an
  older backup on a device that issued numbers after it (it would issue them again).
- Restoring a **normal or automatic** backup as "everything" on another device asks for the **last receipt number and
  last Z-reading number the old device printed** (from the paper) and a tick that the old device is broken, lost or
  retired. The series continues after those numbers; the skipped range is written to the e-journal ("NUMBERS SKIPPED
  AFTER RESTORE") and the audit trail. This is the offline form of COMPLIANCE-PH's "restore first, never restart".
- Copying master data never carries a series, so the new terminal can't collide with the old one.
- The old device's cloud sign-in is never restored; link the new device again (Settings › Cloud account).

## Design

- **Application** (`Application/Backup`): `BackupHandler` (export, move-out, automatic, inspect, stage restore, import
  products), `PostRestoreHandler` (finishes the restore after the database start-up: new terminal for a copy, number
  catch-up for "everything", clears cloud settings and the moved flag, audit). Abstractions `IBackupArchive`,
  `IOpenedBackup`, `IRestoreState`, `IBackupSecretStore`. `CatalogCsvHandler.BuildCsvAsync` is shared so import reuses
  the CSV import rules (docs/CATALOG-CSV.md). `DocumentSeries.SkipTo` only moves forward.
- **Infrastructure.Sqlite** (`Backup/`): `BackupArchive` makes a consistent snapshot with SQLCipher's
  `sqlcipher_export` into a copy under a **random key**, `RestoreFiles` stages the restore next to the database
  (re-keyed to this device's own key) and `DatabaseInitializer` applies it before anything opens the database: it keeps
  a **safety copy** of the replaced database (`universalpos.db.before-restore-<time>.safe`, last 3) and the old field
  key, then moves photos and the field key into place. Each step can be repeated after a crash.
- "Copy master data" empties every table that is not master data (so a table added later is emptied by default), with
  the append-only triggers lifted for that clean-up only and restored in the same transaction.
- **App**: `BackupPage`/`BackupViewModel` (no app chrome so it also works from first run), `BackupFolder`,
  `AutoBackupService` (started from Home when due, never blocks), Home "Needs attention": *Data moved to another
  device* and *No recent backup* (when automatic backup is off and the last file is over 7 days old). Header search:
  "backup", "restore", "move", "transfer".
- Device state: `app_settings` keys `device.moved_at`, `backup.last_at`, `backup.last_automatic_at`,
  `backup.automatic_enabled`. A moved device is read-only through the same check as a revoked device
  (`DeviceAccessState`), so every command refuses to write while reports and exports keep working.
- Permissions v11: `backup.export` (Owner, Admin, Manager; read-only allowed) and `backup.restore` (Owner, Admin;
  restore on a set-up device, move file, read-only allowed). Restoring on a device that is not set up needs only the
  file's passphrase; the restored users then sign in as before. Importing products needs `catalog.manage`
  (`prices.manage` too, as for CSV import).

### File format (`.tmbak`, format 1)

`TMBAK` + version byte + a small clear JSON header (PBKDF2-SHA256 salt and 310,000 iterations, nonce prefix, chunk
size), then the content in **AES-256-GCM chunks of 1 MiB**. The tag of each chunk covers the header, the chunk index
and a last-chunk flag, so a wrong passphrase, a changed byte, a swapped, missing or cut chunk all fail to open.
Content: a length-prefixed JSON block (manifest; the snapshot's random database key; the field-encryption key for
SC/PWD IDs and TINs) followed by a zip with `data.db` (SQLCipher-encrypted) and `photos/`. Nothing about the business
is readable without the passphrase. When a file is opened only the zip goes to the app's private cache folder; the
keys stay in memory, and the folder is emptied when the screen closes (and at the next start).

A file made by a newer app (unknown last migration) is refused with "update this app first"; an older file is brought
up to date by the normal migrations after the restore.

## Tasks

- [x] 1. Application: contracts, `BackupHandler`, `PostRestoreHandler`, permissions v11, moved-device read-only,
  `DocumentSeries.SkipTo`, shared catalog CSV builder.
- [x] 2. Infrastructure: encrypted chunked format, snapshot, open/stage, apply at start-up with safety copy, copy-mode
  clean-up, photos, secure-storage passphrase for automatic backups.
- [x] 3. App: Backup screen, first-run button, Settings and search entries, automatic daily backup, Home reminders,
  restore message after sign-in.
- [x] 4. Tests on real encrypted databases: passphrase/tamper/cut, move + read-only + field key, shift must be closed,
  number catch-up with e-journal gap entry, no going back over issued numbers, copy = new terminal without sales,
  import into another business never overwrites, automatic backup on/off.
- [x] 5. Docs (this file, SECURITY, COMPLIANCE-PH question, ARCHITECTURE roadmap, CHANGELOG 0.16.0 minor).
- [ ] 6. PC run (owner), steps below. 7. Android phone/Z108 run, including a file copied by USB stick.

## PC / phone test (task 6–7)

Use a test business, not the real store data.

1. Device A (PC): Settings › Backup… › passphrase `test-backup-1` twice › **Save backup file**. Save it to Desktop or a
   USB stick. A copy also appears in `Documents\TindahanMate Backups`.
2. Device B (a phone or a second PC user with a fresh install): first-run screen › **Restore from a backup file** ›
   choose the file › passphrase › **Open file**. The summary shows the business, device, counts and last receipt
   number. Try a wrong passphrase first: it must say *Wrong passphrase*.
3. On B choose **Copy to this device**: sign in with A's username and PIN. Products and photos are there, Sales is
   empty, stock is 0, and a sale starts at receipt number 0000000001.
4. On A: make two sales, close the shift, then **Make move file** (confirm). A shows *Data moved to another device* on
   Home and refuses selling, but Reports and BIR records still open.
5. On a fresh device C: restore the move file with **Restore everything**. Sign in; Home, sales, stock and utang match
   A; the next sale continues A's numbers.
6. Another business (a fresh device that chose *Start offline* with a different name): add one product with the same
   barcode as one of A's. Open A's backup file › **Import products**: A's other products are added; the matching one
   keeps this business's name and price.
7. Automatic: on A' (any working test device) turn on *Back up automatically every day* with a passphrase, save, go to
   Home: a `TindahanMate-auto-….tmbak` file appears in the backup folder.

## Questions for the owner

Defaults are built; say if you want any changed.

1. **Passphrase rule.** At least 8 characters; nobody can open a file without it. Default: no "forgot passphrase".
2. **Automatic backup.** Daily, last 7 kept on the device, off until the owner turns it on with a passphrase. Default:
   Home reminds the owner/manager when there is no backup in 7 days.
3. **Who may restore or move.** Default: Owner and Admin; managers may save backups only.
4. **Copy mode and stock.** Default: quantities are not copied (each terminal keeps its own ledger); reorder levels are.
