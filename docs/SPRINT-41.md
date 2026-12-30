# Sprint 41: grid or list on Sell

Asked by the owner on Dec 30, 2026, before the live update. App **0.44.0 (55)**, built on docs/SPRINT-40.md. Change class: **minor**. App only: no migration, no
server change, no new package. No change to receipts, totals or tax.

## What the cashier sees (phones, the Z108 and narrow windows; Sell and Carinderia)

- *More* beside the scan box is now an icon with three dots. It opens the choice of view, and under it Drawer, Held carts, Sales and the others as before.
- **Grid 2 × 2, Grid 2 × 3 or List.** The chosen one is green. A tap changes the products at once and closes the row. The device remembers it.
- **List**: one product per line with its photo or initials, the name on the whole width, and stock, quantity price and price under it. A tap on the line adds it.
- Cards: the stock label no longer covers the initials of a product without a photo.
- PC screens with the products beside the sale stay as they were.

## Notes for developers

- `TillPage.xaml`: templates `GridTile` and `ListTile`; `TillPage.xaml.cs`: `OnViewClicked`, `MarkView`, `SizeTiles`. Preferences `till.smalltiles` and `till.listview`.
- A list line needs a set height: FlexLayout gives an item without one no height at all. The height follows *Font size* in the settings of an Android device.
- `PortalCounterSettingsHandler.FirstApp` stays 0.43.0, the first version that sends its settings.

## Test on a device

1. Sell, three dots, List: the products become lines. Tap one: the green bar counts it.
2. Close and open Sell: it is still a list. Three dots, Grid 2 × 3: cards again.
3. Three dots: Drawer, Held carts and Sales still open.
