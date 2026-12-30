# Sprint 44 — Add product in steps, and products for chosen branches (app 0.45.0)

The owner adds a product by answering short questions, sees only the boxes that service needs, and says which branches sell it.

## What the owner sees

*Products > Add product* opens a pop-up:

1. **Where will you sell it?** Store, Carinderia, Fast food & café or Computers & gadgets. Left out inside a service, or when the business has one service.
2. **About the product.** Store: name, barcode (with the camera), category, brand, unit, price. Carinderia and Fast food: name, category, price. Computers & gadgets: as
   Store, plus serial numbers, specs and warranty. *More details* holds the rest (SKU, tax, packs, opening stock...), never the boxes of another service.
3. **Which branches sell it?** All branches (also later ones) or only the ticked ones. Left out with one branch. The number of counters doesn't matter.

With many boxes the pop-up is wider and has three columns; on a phone it stays one column. *Branches that sell it* on the product's page changes the choice later.

## Rules

- The choice is by branch, never by counter: the counters of a branch share products and stock.
- It is set on the portal only. When a counter changes the product, the server keeps its own list of branches.
- A counter of another branch keeps the record, but doesn't show it in lists, tiles, categories and menus. Scanning it says that it is not sold at this branch. Old
  sales and reports are unchanged. An item that still has stock there stays visible in stock and can be counted or transferred.
- A branch that has stock can't be unticked: move or correct the stock first. No delivery or transfer goes to a branch that doesn't sell the item.
- A counter with an app before 0.45.0 doesn't know the choice and shows every product.

## Installing and testing

Server first, then the app. The counters download the products once more after the update. Then:

1. Add a product for one branch only. It shows on Sell there, and not in another branch.
2. Tick the other branch on the product's page: it appears there within moments.
3. Untick a branch that has stock: the portal says why not.

Tests: `PortalManagementPagesTests.Branches`, `PortalManagementPagesTests.Serials`, `DeviceToCloudTests.SoldAt`, `BusinessAreaPersistenceTests`. The steps were clicked
through in a browser at computer and phone size. Not used on a real device yet.
