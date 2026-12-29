# Sprint 25: a menu people can find their way in

Asked for by the owner on Dec 28, 2026: people got lost in the app. The menu is now **Manage › a service › the same tools in every service**, so someone who
can add stock in the Store can also do it in the Carinderia. App only (0.36.0): no migration, no server update, no new package. Change class: **minor** (no
receipt, total, tax or numbering changes).

## 1. The menu

Four places: **Home, Sell, Manage, Whole business**.

| Place | What it opens |
|---|---|
| Sell | The till of the service sold last. With more than one service, the button in the top bar ("Sell: Store") switches |
| Manage | Store, Carinderia, Fast food & café, Computers & gadgets, E-wallet & bills: only those that are on. With one service, it opens that one directly |
| Whole business | Sales, Customers & utang, Cash drawer, Suppliers, Expenses, All reports, App settings: one set for every service |

- Tools of a service, always in this order: **Products, Stock, Orders, Reports, Settings**. The Store has no Orders; Computers & gadgets has *Orders &
  repairs*; E-wallet & bills has *Services, Wallets, Reports, Settings*. The list is `ServiceMenu` in the Application project; the header search reads it too.
- **PC** (1000 wide and up): sidebar, one service open at a time. **Phones and the Z108**: a bar at the bottom with the four places, tabs with the tools on top.
  The bars make room when the keyboard is open.
- The menu shows only what the person's role allows. Every command still checks the right itself.
- Leaving Sell with items in the cart asks first (hold or clear), as before.

## 2. Products and stock

- **Product page**: *Price* with **Change price** and *Stock at this branch* with **Add stock** are on top. The rest (details, packs, barcodes, wholesale
  prices, label, photo) folds open below.
- **Add stock** posts a normal delivery without a supplier (`InventoryHandler.AddStockAsync`), at the cost typed or, when left blank, the present average.
  An item that never had a cost asks for it. For a supplier delivery, or many items, use *Stock › Receive delivery*.
- **Stock** starts with its actions (Receive delivery, Correct stock, Count stock…). Out and low items come first, with *Add* beside each.
- **Category buttons** on every list where people look for an item: Products, Stock, Receive delivery and the other stock papers, count, transfers, open sack,
  purchase orders, price check, Sell, today's menu, menu board, sizes, recipes and quotations. Only the categories that the service really uses are offered
  (`ItemCategories`), so Computers & gadgets never shows Noodles. One category or none: no buttons.
- Example names in empty boxes fit the service.
- Food services: *Menu items* and *Supplies* are two buttons in Products, with the sold-out switch beside each dish.

## 3. Words

**Branch** = a place. **Counter** = one POS. **Device** = the machine. **Store** = only the sari-sari or grocery service. Only what people read changed; codes,
fields, tables and message kinds keep their names. "Terminal" stays where the BIR uses it. The portal changes its own words in its own update.

## 4. Dark mode

The app has one light look. Some phones darken apps by themselves; the app now refuses that on Android 10 and up, so typed text stays readable.

## 5. Test in Beta

1. Phone or Z108: Home, Sell, Manage, Whole business at the bottom. Open Manage › Store › Products, find an item with a category button, change its price.
2. On the same item, Add stock: type 5, leave the cost blank, Save. The number on hand goes up by 5, and Stock history has the delivery.
3. Manage › Store › Stock: low items first. Tap Receive delivery and pick items with the category buttons.
4. Do the same in Carinderia and in Computers & gadgets: same places, own categories.
5. Sell: switch the service in the top bar; put an item in the cart and tap Manage: it asks before leaving.
6. Sign in as a cashier: no Reports, no Settings of a service.
7. PC: the same in the sidebar.
8. Phone in dark mode: the text you type can be read.
