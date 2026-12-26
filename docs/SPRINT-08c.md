# Sprint 08c — TindahanMate POS: new name and modern, friendly look

Goal: the app looks and feels like a modern product a store owner trusts, and it carries its new name:
**TindahanMate POS** by Fourseventechnology.com, "Your trusted partner in every sale." Asked for by the owner on
Dec 13, 2026, before Sprint 09 (backup/restore). App 0.11.0 (11). No database change, no business-rule change.

Approved design (owner, Dec 13): `/mnt/project-files/design/tindahanmate-palette-home.png` and
`tindahanmate-palette-till.png`, built with the owner's own colour palette. Earlier rounds (green/amber, blue sidebar,
coral, glass) are in the same folder for reference.

## Name change (what changes and what must not)

| Changes | Stays the same (protects data and updates) |
|---|---|
| App name on the home screen, taskbar, window title, Android launcher: **TindahanMate POS** | Android `ApplicationId` **`com.universalpos.app`** (a new id would install a second, empty app) |
| Header, sign-in, first run, about box: name, tagline, "by Fourseventechnology.com" | The release keystore, the database file and its folder, settings and secure storage |
| App icon and splash: new store-awning mark (white store, orange awning) on blue | Code project and namespace names (`UniversalPOS.*`), internal only |
| Printer test page and receipt "software" line | Sync/cloud identifiers |

The Windows data folder comes from the app id and publisher, not the display name (checked in the MAUI source), so
existing data stays. The PC test checks this: after the update, your products and sales are still there.

## Design (as approved and built)

Owner's palette, used exactly:

| Role | Colour | Used for |
|---|---|---|
| Primary | Deep blue `#155EEF` (hover `#1047B8`) | Main buttons, active menu row, links, scan box |
| Secondary | Teal `#0E9384` | Inventory, reports, active category and unit chips, rank badges, tagline |
| Attention | Orange `#F79009` | Add product, the add mark on product tiles, low stock |
| Success | Green `#12B76A` | Pay and Complete sale, healthy stock, payment done |
| Status | Warning `#F79009`, Error `#D92D20`, Info `#2E90FA` | Badges and "Needs attention" rows |
| Neutrals | Background `#F8FAFC`, card `#FFFFFF`, soft `#F1F5F9`, border `#D0D5DD`, text `#101828`, secondary text `#667085`, heading `#0B1F3A` | Everything else |
| Sidebar | Navy `#0B1F3A` | Left menu |

Rules followed: one primary colour; orange only for attention; large checkout buttons (64 px); light backgrounds;
colour always comes with words or an icon; strong contrast.

- **Shapes:** cards 8 px corners, buttons and inputs 6 px (owner asked for less rounding). White cards with a thin
  `#E4E7EC` border, no heavy shadows.
- **Type:** Inter (OFL 1.1), five weights, bundled in the app. **Icons:** since Dec 26 the owner's own set
  (`Resources/Images`, `Icons.cs`, shown with `controls:AppIcon`); Material Symbols Rounded (Apache-2.0, `Symbols.cs`) only for plain
  signs that set lacks (arrows, close, calendar). Licences in `Resources/Fonts/LICENSES.md`.
- **Theme:** always light (owner default).

## Screens (as built)

1. **App frame** (`Controls/ChromeLayout.cs`, state in `Services/Ui/AppChrome.cs`), the ControlTemplate
   `AppChrome` on every signed-in screen: navy sidebar with logo, name, by-line, menu (only what the user may open),
   tagline and version; white top bar with back, screen title, store, date and time, user and Lock. Below 1000 px
   wide (Z108 portrait) the sidebar hides behind a menu button.
   **Header search** (added Dec 15, 2026): a search box in the top bar finds screens, settings, products, customers,
   suppliers and e-wallet services in one list. Logic in `Application/Search` (`SearchPlaces` = the screens and
   settings with English/Tagalog keywords and the permissions that show them; `AppSearchHandler` adds records from the
   existing lookups). UI state per screen in `Services/Ui/HeaderSearch.cs`; results open through
   `AppChrome.OpenAsync`. Below 600 dp the box moves to a row under the top bar, opened by a search button. Add a new
   screen or setting to `SearchPlaces.All` so search can find it.
2. **Home** is a dashboard: greeting ("Magandang umaga/hapon/gabi, Ana!"), shift line and **Start selling**; today's
   sales, gross profit (owner/admin only), utang and stock alerts (reports.view); quick actions (Add product in
   orange); **Needs attention** (missed Z, out of / low stock, overdue supplier bills, no shift, cloud warnings, or
   "All good"); top products today.
3. **Settings** (new screen) holds what used to be the long Home menu: products tools, inventory documents, users,
   roles, business, security, printer, BIR, records, audit log, cloud account, change PIN, sync status, Sign out.
4. **Till:** products on the left and the sale on the right (stacked on narrow screens). Scan box with a blue border,
   teal active category, photo tiles with a stock badge (green, or orange "Low"), price and an orange add mark; cart
   card with initials, −/+ and a blue selected-line highlight; soft total panel; green Pay and Complete sale.
5. **Product photo:** "Add photo (camera or file)" asks Take a photo / Choose a picture file when the device has a
   camera (Android permission CAMERA, asked when first used).
6. **Start, first run, sign-in, lock, approval, join account:** brand header (logo, name, by-line, tagline).
7. Every other screen picks up the new look from the shared styles (buttons, inputs, cards, labels).
8. **Receipts and slips:** two small lines at the very end, "TindahanMate POS" / "by Fourseventechnology.com", after
   the BIR supplier/accreditation footer (or the NOT AN INVOICE line), never instead of it.

## Tasks

- [x] 1. Theme: colours, Inter and icon fonts, shared styles for every control (always light).
- [x] 2. Rename: display name, window title, icon and splash, start/sign-in screens, printer test page, receipt
  software line; app id unchanged.
- [x] 3. App frame (sidebar and top bar); Home dashboard; Settings; Till; product photo by camera or file;
  sign-in, lock and first-run branding.
- [x] 4. Shared styles carry the look to the other screens.
- [x] 5. Compile check, compliance guard, tests, CI (Android and Windows builds).
- [ ] 6. **PC run (owner):** see below.
- [x] 7. Docs: CHANGELOG 0.11.0 (minor), README product name, design notes (this file).

### PC run (task 6)

Close the app, then in PowerShell:

```
cd C:\dev\GenPOS; git checkout claude/project-thread-tv2ygc; git pull
dotnet build src/Clients/UniversalPOS.App -f net10.0-windows10.0.19041.0
dotnet build src/Clients/UniversalPOS.App -f net10.0-windows10.0.19041.0 -t:Run
```

Check:
1. **Your data is still there**: the same products, sales and users as before the update (the rename must not move
   the data folder). The window title says TindahanMate POS.
2. Sign-in and lock show the new brand header; signing in works as before.
3. Home: greeting, Start selling, today's numbers, Needs attention and top products. Tap a Needs attention row.
4. Sidebar: every menu item opens its screen and is highlighted; Back in the top bar works on sub-screens. Make the
   window narrow: the menu button opens and closes the sidebar.
5. Settings has all the old Home tools; Sign out is there.
6. Till: tiles with photos and stock badges, add to cart, −/+, Pay, Complete sale; the receipt preview ends with
   "TindahanMate POS / by Fourseventechnology.com".
7. Product screen: Add photo (camera or file). With a webcam, Take a photo works; otherwise choose a file.
8. A few other screens (Stock, Customers, Reports) look clean and readable.

## Questions for the owner

Defaults are used if you approve without answering.

1. **Colours:** ~~green and mango amber~~ replaced by the owner's own palette (above). **Answered Dec 13.**
2. **Receipt:** print "TindahanMate POS by Fourseventechnology.com" as a small software line at the bottom of each
   receipt? Default: **yes** (it does not replace the BIR-required supplier/accreditation footer later).
3. **Dark mode:** follow the device setting, or always light? Default: **always light** (easier to read in a bright
   store; dark mode can be switched on in Settings).
