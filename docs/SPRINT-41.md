# Sprint 41 — Product pictures from the owner portal (app 0.44.0)

The owner chooses a product's picture on the portal and every counter shows it. **Owner's rule: pictures are not kept in the server's database or its backup.**

## What the owner sees

*Products > a product > Picture*: choose, change or remove. It says how many counters have it ("On 1 of 2 counters") and which don't. The choice is saved at once,
apart from *Save changes*, and what is typed in the product stays.

## Rules

- **Small.** The browser makes the photo at most 480 pixels and about 60 KB before it is sent (`js/picture.js`); the server refuses more than 120 KB.
- **Short stay.** It waits as a file on the volume `tm-pictures`, outside the database and in no backup. Every 15 minutes the API takes away what is older than an hour
  and on every counter, or no longer the product's picture. A counter that stays off doesn't hold it longer than 7 days, if at least one other counter has it.
- **Never the last copy.** A picture that no counter has yet stays until one has it.
- **A counter that is added, or was off for long**, asks for what it misses. A counter that has the picture lends it, through the server, when it is online.
- **The portal** shows it in the same way later: it asks the counters and waits up to 10 seconds. If none that has it is online, the page says so. The owner's browser
  also keeps the pictures it has shown.
- **A photo taken on a counter** stays on that counter. A picture chosen on the portal afterwards replaces it. *Remove* on the portal takes away portal pictures only.
- At most 2,000 pictures of one business wait at a time (about 60 MB).
- If every counter that has a picture is lost, the picture is lost too: choose it again. The counters' own backup files (.tmbak) hold their pictures.

## How it works

The database knows which picture a product has (master record `product_picture`: the SHA-256 of the file) and which counters have it (`sync.picture_holders`). The normal
download of products leaves this kind out, so older apps are not disturbed. The new app asks `POST /api/sync/pictures` (signed) with its own place in the list, what it has
and what it needs; the answer names what changed, what is ready and what others wait for. Then it gets (`GET`) and lends (`PUT`, taken only when somebody waits for it and
the hash fits). A question for a picture is an empty `.want` file next to the pictures, seen by the portal and the API alike.

On the device `PictureSync` runs beside the sync, never inside it, so sales don't wait for pictures. The file is `{product}-{hash}.jpg` in the photos folder. Showing it
(`Product.ShowPicture`) is not a change of the product and uploads nothing. An open Sell screen shows new pictures when it is opened again.

## Installing and testing

Server first (`install.sh` makes the volume and the table), then the app on the counters. Then:

1. Choose a picture on the portal. Within a minute the page, loaded again, says it is on the counters that are online; open Sell on one of them.
2. Turn a counter off, change the picture, turn it on: it has the new one after its next sync.
3. The next day the product's page still shows the picture, now from a counter.

Tests: `DeviceToCloudTests.Pictures` (two counters, one offline, one added later, clearing, other businesses), `PortalManagementPagesTests.Pictures`. Not used on a real
device yet.
