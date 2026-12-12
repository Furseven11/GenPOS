# Catalog CSV format

Used by **Products → Import or export products (CSV)** (Sprint 03). The same file opens in Excel, LibreOffice
or Google Sheets. Export first to get a file in the right shape.

## Rules

- UTF-8, comma separated, first row is the header. Quoted values may contain commas, quotes (`""`) and line breaks.
- **One row per product unit.** The first row of a SKU is the product and its **base unit**; further rows with the
  same SKU are **pack sizes** (e.g. BOX). Product columns may be left blank on pack-size rows.
- Matching is by **SKU**. A new SKU creates a product; an existing SKU updates it. **Nothing is ever deleted**:
  barcodes and pack sizes in the file are added, missing ones are left alone. Deactivate with `active = no`.
- The whole file is checked first. If any row has a problem, **nothing is imported**; the screen lists every
  problem by line so you can fix the file and choose it again.
- Up to 50,000 rows per file (split bigger files).
- Import needs the `catalog.manage` permission, and `prices.manage` as well when the file changes prices (a manager
  can approve).

## Columns

| Column | Required | Meaning |
|---|---|---|
| `sku` | yes | Item code, 1–30 characters: letters, digits, `.` `_` `/` `-`. Stored in upper case. |
| `name` | yes for new | Product name, up to 120 characters. Blank on an existing product keeps the name. |
| `receipt_name` | no | Name printed on receipts, up to 32 characters. Blank = start of the name. |
| `type` | no | `stock` (default), `nonstock` or `service`. |
| `category` | no | Path with `>` between levels, e.g. `Beverages > Soft drinks`. Missing categories are created (3 levels at most). |
| `brand` | no | Brand name. Missing brands are created. |
| `unit` | yes | Unit code that already exists (PC, PACK, BOX, CASE, KG, G, L, ML or one you added under Units). |
| `qty_in_base` | no | How many base units this unit holds. Must be `1` (or blank) on the first row of a SKU. Pack sizes can be added but not changed by import. |
| `barcodes` | no | Barcodes for this unit, separated by `\|`. EAN-8/UPC-A/EAN-13/GTIN-14 shapes need a correct check digit. A barcode already used by another product is an error. |
| `price` | no | All-stores price of this unit, VAT-inclusive, e.g. `25.00`. Blank = no change. A different price adds a new price row starting now (history is kept). Store prices are not in the file. |
| `tax` | no | `VAT` (default), `VAT-EXEMPT` or `ZERO-RATED`. |
| `active` | no | `yes` / `no`. Blank keeps the current state (new products are active). |

## Example

```csv
sku,name,receipt_name,type,category,brand,unit,qty_in_base,barcodes,price,tax,active
COLA-330,Cola 330ml can,,stock,Beverages > Soft drinks,FizzCo,PC,1,4800016644306,25.00,VAT,yes
COLA-330,,,,,,BOX,24,14800016644303,560.00,,
RICE-1KG,"Rice, well-milled 1kg",RICE 1KG,stock,Grocery,,KG,1,,58.50,VAT-EXEMPT,
DELIV,Delivery fee,,service,,,PC,,,50,,
```

## Spreadsheet safety

Exported text that starts with `=`, `+`, `-` or `@` gets a leading apostrophe so a spreadsheet does not run it as
a formula. Import removes that apostrophe again, so an exported file imports back unchanged.
