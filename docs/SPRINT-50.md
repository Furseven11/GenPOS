# Sprint 50: bundle prices

The owner, Jan 2, 2027: a feed sells at ₱44 per KG, with a promo of 25 KG for ₱1,020 and 50 KG for ₱2,030. As quantity prices ("25 or more at ₱40.80") 26 KG got the
promo price for every kilo. The owner chose the rule: **the promo for the 25 KG, ₱44 for the extra**.

App **0.51.0 (62)**, on top of docs/SPRINT-49.md. Change class: **minor** (a new kind of price; totals, tax and series work as before). SQLite migration `S50_Bundles`.
No server migration, no new package. **Update the server before the app.**

## Rules

| KG | Total | How |
|---|---|---|
| 24 | ₱1,056 | 24 × 44 |
| 25 | ₱1,020 | the bundle |
| 26 | ₱1,064 | 1,020 + 1 × 44 |
| 28 | ₱1,152 | 1,020 + 3 × 44 |
| 49 | ₱2,076 | 1,020 + 24 × 44 |
| 75 | ₱3,050 | 2,030 + 1,020 |
| 100 | ₱4,060 | 2 × 2,030 |

- Whole bundles first, the largest first; the rest is at the normal price. The *Wholesale* button does nothing for a unit with bundles.
- The price of a bundle is typed and kept as a **total**, so it is exact also when it does not divide (3 for ₱100).
- A unit has one kind of price: "or more" (as before, nothing changes for stores that use it) or bundles. Up to five per unit, for all branches.
- A larger bundle may not cost more for each than a smaller one. A bundle that is not cheaper than the branch's normal price is not used.
- The portal refuses a bundle that is cheaper than one unit: then the price of one was typed by mistake. In the app, switching the kind converts the filled rows.
- "₱1,064 worth" gives 26 KG: bundles are counted first. The rounding of loose kilos for other amounts is as it was.
- A price the cashier changes, a delivery app's price, an add-on or an agreed price (quotation) is used instead of a bundle. A quotation itself starts from the normal price.

## How it works

- `product_price_breaks.bundle_total`: such a row has no `price`. An older app reads it as "no quantity price" and charges the normal price. The migration reads the
  list from the server once more, and a row that an older version stored without its bundle price gets it then.
- `CartPricer` splits the cart line when it sells it (`PriceBreaks.Split`, `CartPricer.Bundles.cs`): 26 KG is one line in the cart and **two lines of the sale**, 25 KG with
  `price_source` Bundle and `bundle_size` 25, and 1 KG at 44. So each line has one price on the receipt, in reports and in a return.
- Discounts on the line are shared by amount, the last part takes the centavos. SC/PWD and BNPC work per part. Ticked items of a group bill count from the dearer part first.
- Receipt: `25 KG promo  1,020.00`, for more than one `2 x 50 KG promo @2,030.00`.
- A return of a part of a bundle gives back its share: 10 of the 25 KG = ₱408.

Tests: `SalesBundleTests`, `SalesBillSplitTests` (dishes with add-ons and ticked items), `DeviceToCloudTests.QuantityPrices`, `PortalManagementPagesTests.QuantityPrices`.
The screens were drawn with made-up data at computer and phone size. Not tried on a real device or printer.
