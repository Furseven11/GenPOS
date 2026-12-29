# Sprint 36: quantity prices on the owner portal

First of the four portal tasks the owner approved on Dec 29, 2026 (then: stock transfers, items with serial numbers, settings per counter). Each is reviewed
before the next starts; one live update when all four are done. Change class: **minor**. No migration, no package, **no app update**: counters with app 0.34.0
or newer already take quantity prices from the server (docs/SPRINT-20.md).

## What the owner sees

- *Products › one product* and *Add product* have a **Quantity prices** table: unit, from quantity, price each. An empty line is always there; emptying a
  line removes it. A product sold by one unit shows no unit to choose. Up to five prices per unit, as on the counter.
- *Products* shows them under the normal price: "10+ KG ₱45.00".
- After an error the lines stay as they were typed.

## Rules

- They apply to **all branches**, because the counters read quantity prices only from the all-branches price list. Per branch would need an app update.
- A larger quantity must have a lower price, and the first one must be lower than the unit's normal all-branches price. The second rule is also checked when
  only the normal price is lowered. The counter's own form does not have that second rule.
- A branch whose own price is below a quantity price is pointed out under the table. The counter there charges the quantity price once the quantity is
  reached, so buying more costs more. That is how `PriceBreaks.Apply` has worked since Sprint 05; not changed here.
- Rows are only added, never changed: a removed price is a row without a price from now on. Earlier sales keep their price.
- The form remembers what it showed. A unit the owner left alone is not touched, also when a counter changed it meanwhile; a unit that both changed is refused.

## How it works

`PortalCatalogHandler` / `PortalNewProductHandler` write a master record of kind `price_breaks` in the same form as a device's `catalog.price_breaks.set`, in the
product's transaction. The checks and the difference (`PriceBreaks.Checked`, `Changes`) moved from `ProductSalesSetupHandler` to the domain, so app and portal
share them. Audit: part of `product.edited`.

Tests: `DeviceToCloudTests.QuantityPrices` (portal to two real tills and back, the totals they charge), `PortalManagementPagesTests.QuantityPrices` (the pages).
The pages were looked at in Chromium at computer and phone size with made-up data. Not tried yet on a real device.
