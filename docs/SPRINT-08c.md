# Sprint 08c — TindahanMate POS: new name and modern, friendly look

Goal: the app looks and feels like a modern product a store owner trusts, and it carries its new name:
**TindahanMate POS** by Fourseventechnology.com, "Your trusted partner in every sale." Asked for by the owner on
Dec 13, 2026, before Sprint 09 (backup/restore). App 0.11.0 (11). No database change, no business-rule change.

Mock-ups: `/mnt/project-files/design/tindahanmate-home-mockup.png`, `tindahanmate-till-mockup.png` (the emoji in the
mock-ups stand in for the icon set and product photos).

## Name change (what changes and what must not)

| Changes | Stays the same (protects data and updates) |
|---|---|
| App name on the home screen, taskbar, window title, Android launcher: **TindahanMate POS** | Android `ApplicationId` **`com.universalpos.app`** (a new id would install a second, empty app) |
| Header, sign-in, first run, about box: name, tagline, "by Fourseventechnology.com" | The release keystore, the database file and its folder, settings and secure storage |
| App icon and splash: new store-awning mark in amber on green | Code project and namespace names (`UniversalPOS.*`), internal only |
| Printer test page and receipt "software" line | Sync/cloud identifiers |

The Windows data folder comes from the app id and publisher, not the display name (checked in the MAUI source), so
existing data stays. The PC test checks this: after the update, your products and sales are still there.

## Design direction

- **Colours:** deep tindahan green `#0F5D4E` / `#0F766E` (primary), mango amber `#F5A524` (call to action, logo),
  soft off-white background `#F4F6F3`, white cards with a light shadow, red only for warnings. Dark mode follows the
  device with the same palette.
- **Type:** Inter (free, OFL licence), bundled in the app so it looks the same offline on every device. Big, bold
  numbers for money.
- **Icons:** Material Symbols Rounded (free, Apache-2.0) as an icon font: no package, just a font file.
- **Shapes:** 12–16 px rounded corners, 64 px touch targets kept for the Z108's 8" screen.
- **Language:** plain English; Filipino greeting on Home ("Magandang umaga/hapon/gabi").

## Screens

1. **App header** on every main screen: logo, name and tagline, store, signed-in user, date and time, version,
   Lock button.
2. **Home** becomes a dashboard: greeting, a big **Sell** banner, tiles with icons and live numbers (today's sales,
   drawer, utang owed, low stock, payables), a Today panel for owners (sales, profit, expenses), warnings in amber.
3. **Till:** cart as a card with a selected-line highlight, a large total panel, quick pay buttons (Cash, GCash,
   Utang), a search box on top, category chips, product tiles with photo or icon, price and stock (low in red).
4. **Sign-in and lock:** branded, larger PIN pad.
5. **Every other screen** (about 45) gets the new look through shared styles: cards, inputs, pickers, buttons,
   lists, section titles, messages. Layouts stay where they work; only clear clutter gets reworked.
6. Portrait (Z108, 800 × 1280) and landscape (PC) both checked.

## Tasks

- [ ] 1. Theme: colours, Inter and icon fonts, shared styles for every control; dark mode.
- [ ] 2. Rename: display name, window title, icon and splash, About, printer test page; keep the app id.
- [ ] 3. App header control; Home dashboard; Till; Sign-in/Lock/First run.
- [ ] 4. Pass over all other screens for spacing and consistency.
- [ ] 5. Compile check, compliance guard, CI green (Android and Windows builds).
- [ ] 6. PC run: data still there after the update; walk through the main screens.
- [ ] 7. Docs: CHANGELOG 0.11.0 (minor), README/CLAUDE.md product name, design notes.

## Questions for the owner

Defaults are used if you approve without answering.

1. **Colours:** green and mango amber as in the mock-ups? Default: **yes**.
2. **Receipt:** print "TindahanMate POS by Fourseventechnology.com" as a small software line at the bottom of each
   receipt? Default: **yes** (it does not replace the BIR-required supplier/accreditation footer later).
3. **Dark mode:** follow the device setting, or always light? Default: **always light** (easier to read in a bright
   store; dark mode can be switched on in Settings).
