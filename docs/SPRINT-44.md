# Sprint 44 — Add product in steps, and products for chosen branches (app 0.45.0)

The owner adds a product by answering short questions, sees only the boxes that service needs, and says which branches sell it.

## What the owner sees

*Products > Add product* of a service opens a pop-up. The list of all services has no Add product: a product is added inside its service (owner, Dec 30).

1. **About the product.** Store: name, barcode (with the camera), category, brand, unit, price. Carinderia and Fast food: name, category, price. Computers & gadgets: as
   Store, plus serial numbers, specs and warranty. *More details* holds the rest (SKU, tax, packs, opening stock...), never the boxes of another service.
2. **Which branches sell it?** All branches (also later ones) or only the ticked ones. Left out with one branch. The number of counters doesn't matter.

The name on the receipt follows the name until it gets its own words. The **+** beside Category and Brand asks a new name in a small pop-up; the form stays open, the
new one is chosen, and on the portal it is saved together with the product (`GroupPick.razor`, `js/group-pick.js`). In the app it is saved at once.

With many boxes the pop-up is wider and has three columns; on a phone it stays one column. *Branches that sell it* on the product's page changes the choice later.

## Rules

- The choice is by branch, never by counter: the counters of a branch share products and stock.
- It is set on the portal only. When a counter changes the product, the server keeps its own list of branches.
- A counter of another branch keeps the record, but doesn't show it in lists, tiles, categories and menus. Scanning it says that it is not sold at this branch. Old
  sales and reports are unchanged. An item that still has stock there stays visible in stock and can be counted or transferred.
- A branch that has stock can't be unticked: move or correct the stock first. No delivery or transfer goes to a branch that doesn't sell the item.
- A counter with an app before 0.45.0 doesn't know the choice and shows every product.

## Each service has its own forms

"Each module now has each own form" (owner, Dec 30). On the portal and in the app:

- A form offers the categories and brands that the service's products use or that were made in it, and names that nobody uses yet. The starter names that every
  business gets (`BuiltInCatalog`) are a store's goods, so other services leave out the unused ones. What a product already has stays on its own page.
- Deliveries, orders, counts, transfers and moves list only the service's items. A scanned or typed item of another service is refused with the name of its service;
  the server refuses it in a delivery too. So a delivery no longer brings an item into a service by itself: tick the service on the product first.
- Recipes offer the stock items of the dish's food services; meals and the menu board those of Fast food; a repair job those of Computers & gadgets.
- An item can still be used in several services (*Used in*, *Use an item from another service*), and stock can still be moved between services.
- The SKU stays one series for the whole business. Price check in the app still finds every item.

## Installing and testing

Server first, then the app. The counters download the products once more after the update. Then:

1. Add a product for one branch only. It shows on Sell there, and not in another branch.
2. Tick the other branch on the product's page: it appears there within moments.
3. Untick a branch that has stock: the portal says why not.
4. Open Computers & gadgets, Receive delivery, and scan a store item: it is not added, and the page says it is in Store.

Tests: `PortalManagementPagesTests.OwnForms` (every form of every service), `ServiceStockPersistenceTests`, `PortalManagementPagesTests.Branches`,
`PortalManagementPagesTests.Serials`, `DeviceToCloudTests.SoldAt`, `BusinessAreaPersistenceTests`. The pop-ups were clicked through in a browser at computer and phone
size. Not used on a real device yet.
