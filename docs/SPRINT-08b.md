# Sprint 08b — Faster product setup, barcode labels, Bluetooth printers and discount records

Goal: adding a product takes seconds, because the app already knows the common Philippine brands, categories and units,
numbers the SKU itself, copies the name to the receipt name and makes a barcode you can print or save. Receipts can go to
a **Bluetooth** thermal printer as well as a network (Wi-Fi/LAN) one. Every discount records who got it.

Asked for by the owner on Dec 13, 2026 after the first Sprint 08 test. The roadmap's Sprint 09 (backup/restore and
hardening) comes right after this one. App 0.10.0 (10). Migration `S8b_ProductSetup`. Permissions catalogue unchanged.

## Status

**Approved Dec 13, 2026.** Owner's answers: SKU is plain 6 digits; the customer's name and ID on a discount are
**optional**; labels follow the printer's paper width; add all built-in brands, and users hide what they don't sell.
ZXing.Net approved. **Built Dec 13** (app 0.10.0 (10), migration `S8b_ProductSetup`); waiting for the owner's PC run
(task 5) and the Z108 (task 6).

## As built

- **SKU.** A new product's SKU box shows the next number: the highest all-digit SKU + 1, 6 digits (`000124`). SKUs
  with letters are ignored. Two devices working offline may suggest the same number; the second save is refused
  ("already used") until sync arrives, and the user types another.
- **Receipt name** follows the name while you type (first 32 letters). Once you change it yourself it stays as typed.
- **Barcode on new products.** Without a scanned code, the barcode box is filled with a new in-store EAN-13 (prefix
  20, never clashes with makers' codes). Scan the maker's barcode to replace it, or clear the box for none.
- **Label.** The product screen shows a label card: name, price per base unit, the barcode as bars (EAN-13 when the
  code is a valid 13-digit EAN, else Code 128) and as a QR code, the number and the SKU. Both hold the barcode
  number, so either one scans at the till. **Save as image** saves a PNG of the card named after the product, e.g. `Cola 330ml can.png` (Windows: a save dialog; Android:
  the system file picker). **Print label** prints it on the receipt printer using the printer's own barcode and QR
  commands, sized by the paper width. **Products › Print labels for this list** prints one label per listed product
  (up to 50; search first to choose them).
- **Built-in lists.** 291 brands, 24 categories with 46 sub-categories and 23 extra units are added once on first
  run or on upgrade (app setting `catalog.builtin_lists_version` = 1). Each has a fixed ID per business. A name the
  business already has is skipped, and anything hidden or renamed is never re-added. Brand names are their owners'
  trademarks, used as labels only. The list is a starting point; tell me what to add or drop.
- **Printers.** Printer settings now offer *Network printer (LAN or Wi-Fi)* and *Bluetooth printer*. Bluetooth: pair
  the printer in Android or Windows Bluetooth settings, then **Find paired printers**, choose it, **Print a test
  page** (the test page now includes a barcode and a QR code). Android asks once for the "Nearby devices" permission
  (Android 12+); no location permission is used. Receipts, slips, readings, labels and the cash drawer (if wired to
  the printer) all go to the chosen printer.
- **Discount record.** At payment, a sale with a cashier or manager discount asks "Record the customer's name and
  ID?" (Record / Skip). Both boxes are optional. The ID number is encrypted on the device; sale details show
  "discount for Juan Cruz · ID ••••1234". Not printed and not in the outbox payload (only name and last 4).
- **Label style** (owner request): the label shows the **barcode** by default; a "Label shows" picker on the label card
  switches to the QR code or both. The choice is remembered on the device and used for list labels too.
- **Stock on hand** (owner request): the product screen shows this store's stock on hand ("3 SACK + 12 KG", low/out
  in red) with a Stock history button, and the product list shows it on each line. Needs inventory.view.
- **Price check** accepts a barcode, an SKU or part of a name; several matches show as a list to tap.
- **Package:** ZXing.Net 0.16.11 (Apache-2.0) in the app only. PNG pictures are written by our own small encoder.

## How to test on the PC (task 5)

```powershell
cd C:\dev\GenPOS; git checkout claude/project-thread-tv2ygc; git pull
dotnet build src/Clients/UniversalPOS.App -f net10.0-windows10.0.19041.0
dotnet build src/Clients/UniversalPOS.App -f net10.0-windows10.0.19041.0 -t:Run
```

1. The header shows 0.10.0. **Settings › Catalog setup**: brands and categories are filled in; hide one brand.
2. **Products › Add product**: the SKU shows the next number and the barcode box has a store barcode. Type a name:
   the receipt name copies it. Change the receipt name, then the name again: your receipt name stays. Save.
3. The product screen shows the **Barcode label**. Tap **Save as image** and open the PNG. Scan the QR code or the
   bars with a phone camera or the scanner: it reads the barcode number.
4. **Print label** with the printer set to preview only: it asks you to set up a printer. With a network or
   Bluetooth printer: the label prints with bars and a QR code.
5. **Settings › Printer › Bluetooth printer**: pair a Bluetooth thermal printer in Windows first (if you have one),
   **Find paired printers**, choose it, **Print a test page**.
6. **Products**: search a few items, **Print labels for this list**.
7. Till: sell with a 10 % discount; at payment tap **Record**, enter a name and an ID; open the sale in **Sales**:
   "discount for … · ID ••••1234". Sell another with a discount and tap **Skip**: nothing is recorded.
8. **Price check**: type part of a product name, then an SKU.
9. Open a stock item: the stock on hand shows at the top; the product list shows it per line. On the label card,
   switch **Label shows** between Barcode, QR code and both.

## What the app did before this sprint

- SKU is typed by hand. The receipt name is optional (an empty one prints the product name), but the box stays empty.
- "Generate" creates an in-store EAN-13 barcode, but the app never shows it as bars or a QR code.
- Brands start empty. Categories start empty. There are 14 built-in units (PC, PACK, BOX, CASE, KG, G, L, ML, SACK,
  TRAY, DOZEN, BUNDLE, BOTTLE, CAN).
- Printers: preview only, or a network printer (ESC/POS on port 9100). A Wi-Fi thermal printer already works this way.
- SC/PWD discounts already record the beneficiary (name and ID, encrypted). Cashier and manager discounts record nothing
  about the customer.
- Price check accepts a scan only. The till and the product list already search by name, SKU or barcode.

## Plan

| # | Item | Design |
|---|---|---|
| 1 | **SKU auto number** | A new product gets the next number, e.g. `000124` (6 digits, one more than the highest numeric SKU). Still editable. A typed SKU that is already used is refused, as today. |
| 2 | **Receipt name copies the name** | While you type the name, the receipt name box fills with the same text (cut to 32 characters). Once you edit the receipt name yourself, it stops copying. |
| 3 | **Barcode and QR label** | The product screen shows the barcode as bars (EAN-13, or Code 128 for other codes) and a QR code. The label shows the name, price, unit and SKU. **Save as image** (PNG to the Pictures folder on Windows, the share sheet on Android) and **Print label** on the receipt printer. The QR code holds the barcode number, so any scanner that reads QR codes adds the item. Labels for several products at once from the product list. |
| 4 | **Built-in brands, categories and units** | About 150 brands common in sari-sari stores and groceries in the Philippines (food, drinks, snacks, personal care, household, rice, and agrivet feeds and medicines), about 30 categories, and new units (SACHET, ROLL, REAM, PAIR, SET, METER, GALLON, JAR, POUCH, CUP, TIE, BAG and others). Gathered from public sources and checked by hand. Added once on first run or upgrade, never duplicated. You can hide any of them and add your own as today. |
| 5 | **Bluetooth printer** | New printer type **Bluetooth**: pick a paired printer from a list, then test print. Android uses classic Bluetooth (SPP), which most cheap 58/80 mm thermal printers support. Windows uses the paired printer's Bluetooth serial link. The network type stays for Wi-Fi and LAN printers. |
| 6 | **Discount records** | When a cashier or manager discount is given, the sale offers boxes for the customer's name and ID number (both optional). When filled in, they are saved with the sale for internal use only, never printed. The ID number is encrypted like other ID numbers, and shown masked (last 4) in the sale details. |
| 7 | **Price check by name or SKU** | Type a name, SKU or barcode and pick from the matches, same as the till search. |

### New package (needs your OK)

- **ZXing.Net** (free, Apache 2.0, pure C#): turns a code into a barcode or QR pattern. The app draws the image itself,
  so no graphics package is needed. Thermal printers print barcodes and QR codes with their own built-in commands.
- Bluetooth uses what Android and Windows already include, so it needs no package.

### Database changes (additive)

- `sales.discount_recipient_name`, `discount_recipient_id_encrypted`, `discount_recipient_id_last4` (as built: three
  nullable columns on the sale instead of a separate table, because a sale has at most one such record).
- Seeded brands, categories and units use fixed IDs, so every device of the business creates the same rows.

## Questions for the owner

Defaults are used if you approve without answering.

1. **SKU format:** plain 6-digit numbers (`000124`), or a prefix such as `P-000124`? Default: **6 digits, no prefix**.
2. **Discount records:** required for every cashier or manager discount, or optional? Default: **name required, ID
   number optional** (a manager can skip both).
3. **Label size:** 58 mm or 80 mm labels on the receipt printer, or both? Default: **follows the printer's paper width**.
4. **Built-in brands:** add all of them to every store, or let you pick which groups to add (sari-sari, grocery,
   agrivet)? Default: **add all; hide the ones you don't sell**.

## Tasks

- [x] 1. Domain and Application: SKU numberer, discount record (encrypted), seed lists, label data. Unit tests.
- [x] 2. SQLite: migration `S8b_ProductSetup`, seed on upgrade, tests.
- [x] 3. App: product screen (SKU, receipt name copy, barcode/QR label, save, print), labels from the list, Bluetooth
        printer set-up and printing, discount record on the till, price check search. 0.10.0.
- [x] 4. Tests, compile check, CI green.
- [ ] 5. Run on the owner's PC (and pair a Bluetooth printer if you have one).
- [ ] 6. Z108: built-in printer labels; Bluetooth printer from the Z108.
- [x] 7. Docs: CHANGELOG 0.10.0 (minor), DATABASE, HARDWARE-Z108 printer notes.
