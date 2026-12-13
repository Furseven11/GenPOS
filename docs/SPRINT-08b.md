# Sprint 08b — Faster product setup, barcode labels, Bluetooth printers and discount records

Goal: adding a product takes seconds, because the app already knows the common Philippine brands, categories and units,
numbers the SKU itself, copies the name to the receipt name and makes a barcode you can print or save. Receipts can go to
a **Bluetooth** thermal printer as well as a network (Wi-Fi/LAN) one. Every discount records who got it.

Asked for by the owner on Dec 13, 2026 after the first Sprint 08 test. The roadmap's Sprint 09 (backup/restore and
hardening) comes right after this one. App 0.10.0 (10). Migration `S8b_ProductSetup`. Permissions catalogue unchanged.

## Status

**Approved Dec 13, 2026.** Owner's answers: SKU is plain 6 digits; the customer's name and ID on a discount are
**optional**; labels follow the printer's paper width; add all built-in brands, and users hide what they don't sell.
ZXing.Net approved. Building.

## What the app does today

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
| 6 | **Discount records** | When a cashier or manager discount is given, the sale offers boxes for the customer's name and ID number (both optional). When filled in, they are saved with the sale for internal use only, never printed. The ID number is encrypted like other ID numbers, and shown masked (last 4) in the sale details and the discount report. |
| 7 | **Price check by name or SKU** | Type a name, SKU or barcode and pick from the matches, same as the till search. |

### New package (needs your OK)

- **ZXing.Net** (free, Apache 2.0, pure C#): turns a code into a barcode or QR pattern. The app draws the image itself,
  so no graphics package is needed. Thermal printers print barcodes and QR codes with their own built-in commands.
- Bluetooth uses what Android and Windows already include, so it needs no package.

### Database changes (additive)

- `sale_discount_records` (sale, name, `id_number_encrypted`, `id_last4`, discount amount, user).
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

- [ ] 1. Domain and Application: SKU numberer, discount record (encrypted), seed lists, label data. Unit tests.
- [ ] 2. SQLite: migration `S8b_ProductSetup`, seed on upgrade, tests.
- [ ] 3. App: product screen (SKU, receipt name copy, barcode/QR label, save, print), labels from the list, Bluetooth
        printer set-up and printing, discount record on the till, price check search. 0.10.0.
- [ ] 4. Tests, compile check, CI green.
- [ ] 5. Run on the owner's PC (and pair a Bluetooth printer if you have one).
- [ ] 6. Z108: built-in printer labels; Bluetooth printer from the Z108.
- [ ] 7. Docs: CHANGELOG 0.10.0 (minor), DATABASE, HARDWARE-Z108 printer notes.
