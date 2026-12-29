# Sprint 28: brands, categories and deleting on the owner portal

Asked for by the owner on Dec 29, 2026: brands could not be added on the portal, and the owner wants to delete items, brands, suppliers and similar
records completely. Change class: **minor**. Migration `S28_DeletedRecords` (cloud only), no new package. The devices need an app update only for
taking an erased record off the device; older apps hide it.

## Brands and categories

- Pages *Categories* and *Brands* (menu *Whole business*, and buttons on *Products*): add, rename, hide, put a category under another one, see how many
  products use it. The same name twice in one place is refused.
- *Add product* and *Edit product* have a brand, and a new category or brand can be typed there.
- They travel to the counters as any other master data (`catalog.category.saved`, `catalog.brand.saved`).

## Deleting

*Delete* stands at the bottom of a product, category, brand, customer or supplier. The next page says what will happen before anything is deleted:

| The record | What happens |
|---|---|
| Never used | Deleted completely: its rows, prices and barcodes go. SKU and barcodes can be used again |
| Has sales, stock, a debt or payments | Removed from selling and from every list. Old records stay (BIR retention, append-only records). Barcodes are free, the SKU is not |
| Category or brand | Always deleted completely. Its products stay, without it; sub-categories move one step up |

"Used" is worked out in `PortalCatalogStore.UseAsync` from the reporting tables and from every other uploaded record that names the id. It is checked again
inside the deleting transaction, under the stock lock. If the answer changed since the page was opened, nothing is deleted and the owner is asked again.

### The mark

`sync.master_records` keeps one small row per deleted record (`deletedAt`, `erased`, a higher row version). Without it an offline counter would not hear of
it, or would bring the record back. For an erased product the SKU becomes `DEL-…`. For an erased customer or supplier the name and code stay in it; phone,
address, contact person, notes, TIN and credit limit are wiped, also from the uploaded copies. Server backups made before the deletion still hold the
record until they are rotated out.

### Counters that were offline

- An edit made on a counter after the deletion does not bring the record back: the server wins and the conflict is logged.
- A sale, stock entry or debt that a counter recorded before it heard of the deletion is always accepted. The mark then changes from erased to "has
  records", and a customer who owes money shows in the Utang report.
- On a device with this version an erased record is removed, unless something on that device names it (`UnusedRecords`). Older apps switch it off.

### Rights

`tm_portal` may delete from the reporting product, category, customer, supplier and stock level tables and from `sync.master_records` and
`sync.master_conflicts` (`db-roles.sql`, set by install.sh). It still can't change or delete sales, stock movements or ledger lines. Each deletion is in the
audit trail (`product.deleted` and so on), and another business gets "not found".

Tests: `DeviceToCloudTests.Deleting` (real devices), `PortalManagementPagesTests.Deleting` (pages).
