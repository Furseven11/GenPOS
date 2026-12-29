# Sprint 32: receive many items fast on the owner portal

The owner asked on Dec 29, 2026: add a product without leaving *Receive delivery*, scan items one after another and fill in quantity and cost later,
and write a remark on an item. About damaged goods they decided: an item that is not good is deleted from the list; what stays is received in full,
and the remark is only words. Change class: **minor**. Migration `S32_DeliveryDrafts` (cloud only), no NuGet package, no app update.

## What the owner sees

- **Scan barcodes one after another**: each scan (USB or Bluetooth scanner, or typed and Enter) adds the item to the list and the box is ready for the
  next. The barcode icon in the box (as on the app's Sell screen) opens the camera and does the same with a phone or a webcam and keeps reading until *Done*. An item already on the list is shown, not added
  twice. An item with serial numbers then takes the serial of each unit (docs/SPRINT-38.md).
- **A scanned barcode that is not in the products** asks at once: *Add now* opens the form with the barcode filled in, *Skip* leaves it off the list. Codes
  scanned meanwhile wait in line, and the camera opens again afterwards. One typed on a line gets *Add product* beside it. The delivery behind the form keeps everything typed, and the new product (its pack, when one was entered) lands on its line.
- **Finish later**: the list is kept on the server about a second after each change, also half filled in. *Unfinished deliveries* on the same page
  opens it again, on any device, or throws it away. Nothing is in the stock before *Receive into stock*.
- **×** takes an item off the list at once, with *Undo*. **Remark** (120 characters) shows on the delivery's record.
- A delivery can have 200 lines (was 100).

## How it works

- `NewItemPopup.razor` stands inside the delivery's form. Its boxes are disabled while closed, so they are never sent by accident. The pop-up styles
  (`.popup*`) and the opener (`data-popup`, `data-popup-close`, *Leave without saving?*) in `portal.js` are for every pop-up on the portal.
- `reporting.delivery_drafts` holds what was typed (jsonb), with row-level security; only `tm_portal` writes and deletes it. It is a note, not a record. The
  draft has the delivery's id, so receiving twice counts once and a late save can't bring a received one back.
- Each page has its own id. A page may write over a draft only when it kept it last or opened that version; otherwise it is told that another device
  changed it, and it can't receive the old list either.
- Remarks are in `reporting.portal_stock_documents.line_remarks` (movement id to text). Counters don't download them.
- The camera uses the browser's `BarcodeDetector` (Android) and otherwise ZXing, `wwwroot/js/zxing` (`@zxing/library` 0.21.3, free, licence beside
  it), loaded only then. Pictures never leave the device. `Permissions-Policy` is now `camera=(self)`; the browser still asks the owner first.

Tests: `PortalManagementPagesTests.NewItem`. The scripts were tried in Chromium with a video of real EAN-13 codes, not yet on a real phone or scanner.
