# Sprint 53: one pack in several sizes

The owner, Jan 2, 2027: "1 sack is 50kls and can be sold also 25KLs as sack is this not allowed?" It was not: a product could have each unit once, so a second SACK was
refused.

App **0.53.0 (64)**, on top of docs/SPRINT-51.md and docs/SPRINT-52.md, which goes out with it. Change class: **minor** (names of packs only; totals, tax, series and readings work as
before). No migration and no new package. **Update the server before the app, and run `deployment/cloud/db-roles.sql` again in that update**: `tm_portal` gets INSERT and
UPDATE on `reporting.units`.

## What the owner sees

| Where | What |
|---|---|
| Add product, a product's page (app and portal) | Choose SACK twice, with 25 and with 50. Each has its own price and barcodes |
| Sell, receipt, receiving, stock, purchase orders, transfers, recipes | "SACK 25 KG" and "SACK 50 KG" |
| Half kilo at its own price | Add KG again with 0.5: "PACK 0.5 KG" |
| Product list file (CSV) | The same pack twice with different sizes is accepted; exported sizes are read back |

The stock stays one number in the base unit. Selling one SACK 25 KG takes 25 KG.

## Rules

- A product with one size keeps the plain unit ("SACK"), as before. When it gets a second size, the first one reads "SACK 50 KG" on that product.
- What a sized pack holds can't be changed. Remove it and add the right one.
- The same pack with the same size twice is refused.
- Sizes don't appear in the lists where a unit is chosen: there one picks SACK and types what it holds.

## How it works

- Prices, barcodes, stock, quantity prices, sale lines and sync are all keyed by product and unit. So a size is **its own unit record**: code `SACK-25-KG`, name `SACK 25 KG`, no
  decimals. Nothing that is keyed by unit had to change.
- Its id comes from the tenant and the code (`SeedIds.Unit`), so two counters and the portal that add the same size while offline make the same record.
- `PackSizes` (Domain) makes and reads the codes and decides the label. Screens use `UnitOfMeasure.Label`, `Product.UnitLabel` and `PortalUnit.Label`, never `Code`.
- The unit is saved and sent before the product that uses it. An older app gets it as an ordinary unit, sells it correctly and shows the code.

## Known limits

- Where only the unit is known and not the product (stock history, older delivery documents, the portal's product list), a plain SACK that has a second size next to it reads
  "SACK" and not "SACK 50 KG".
- Not tried on a real Z108 or printer.

## Update check

Jan 2, 2027: a server database and two counters filled by the live 0.47.0 code (c77e5b6), one sale still waiting, were opened by this version. Migrations and rights ran straight
through, the old sales and stock were unchanged, the waiting sale was sent, a delivery with an expiration date reached both counters, and two sizes added on one counter were sold
on the other. So live can go from 0.47.0 to 0.53.0 in one install. Between 0.52.0 and 0.53.0 there is no migration.
