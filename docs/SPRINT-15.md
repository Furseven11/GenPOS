# Sprint 15: one place per business

App 0.27.0 (30). Migration `S15_ProductAreas` on the device. The server and the portal need no update.

## 1. What the owner asked

"Each type of service must have its own module for add supply, edit supply, update, report. If I add stock for the carinderia, I just go to
Carinderia, and all about the carinderia, setup and settings, is already there." And: when a device is offline, the app keeps the same easy screens.

## 2. The menu

| Part | What is in it |
|---|---|
| Home | One card per business with **Take orders** / **Sell** and **Open**, when the store runs several |
| Your businesses | Store, Carinderia, Fast food & café, Computers & gadgets, E-wallet & bills: only the ones that are on |
| Whole business | Sales, Customers & utang, Cash drawer, Suppliers, Expenses, All products, All stock, Reports, Settings |

A store with one business gets a simpler menu: **Sell** (or **Take orders**) and its one business. *All products* and *All stock* are left out, because
the business already shows everything.

## 3. The screen of a business

| Part | Store | Carinderia | Fast food & café | Computers & gadgets |
|---|---|---|---|---|
| Sell | Sell, price check | Take orders, open orders | Take orders, ready list | Sell, serials, claims, quotations, reservations, installments |
| Products | Products, add | Menu items, add, supplies, add a supply, today's menu | same as Carinderia | Products, add |
| Stock | Receive, on hand, adjust, count and history (all four), and open sack for the Store | | | |
| Reports | Only this business | Dishes, orders, stock used, purchases | Sizes, meals, late orders, stock used | Gadgets reports and its products |
| Settings | Categories, import | Carinderia settings, recipes | Set-up, menu board, sizes, meals, add-ons, recipes | Lenders, parts, deposit rule |

People see only the tiles they have the right to use. The Application layer still checks every command.

## 4. Design

- `products.areas` (flags: store 1, carinderia 2, fast food 4, gadgets 8) says which businesses use a product. It is a label for lists and
  reports. There is still **one** stock, one price list, one receipt series and one X/Z.
- A new product goes to the business it was added from. Without one: menu items to Carinderia and Fast food, serial-tracked items to Computers &
  gadgets, everything else to Store.
- The update places existing products the same way. Ingredients of recipes also go to Carinderia and Fast food.
- **Use a product you already have** shows an item of another business in this one too. Receiving an item in a business does the same.
- Nothing can disappear: a product whose business is switched off shows in every business that is on.
- Sell shows items of Store and Computers & gadgets. The Carinderia till also shows goods marked Carinderia **that have a price** (a cola), not supplies.
- Reports of a business count a sale by the till that sold it, so a cola sold at the Carinderia is in the Carinderia report only. Store and Computers
  & gadgets share one till, so there the item decides. An item in both counts in both.
- `areas` travels in the product's sync payload. An app from before this sprint ignores it and does not change it.

## 5. Offline

The menu, the business screens and their lists read only the device's own database. Losing the internet changes no screen and opens none; Home and
*Sync* say that changes are waiting to upload.

## 6. Shared on purpose

Customers and utang, the cash drawer, suppliers, expenses and sales stay under *Whole business*. A customer owes the store, not one counter, and the
BIR wants one receipt series and one X/Z per machine.

## 7. Test steps for the owner

Back up first (*Settings › Backup*). The app also makes its own copy before it updates the database.

1. *Settings › What does this store sell?*: turn on Store and Carinderia. The menu shows both under *Your businesses*.
2. Home shows a card for each. **Take orders** on the Carinderia card opens the order screen.
3. Open **Carinderia**. Tap **Add a supply**: type "Cooking oil". *Used in* already says Carinderia. Save.
4. Back in Carinderia, tap **Receive stock**: find Cooking oil, 5 pieces, a cost, **Post**.
5. *Carinderia › Stock on hand* shows 5. Open **Store**: Cooking oil is not in its products or stock.
6. *Carinderia › Adjust stock*: take 1 out as spoiled. Stock on hand shows 4.
7. *Carinderia › Use a product you already have*: tap an item of the Store. It now shows in both, with the same stock.
8. *Carinderia › Count and history › Start a stock count*: only Carinderia items are listed.
9. Sell a dish in Carinderia and an item in Store. Each one's report shows only its own sale. *Reports* in the menu shows both.
10. While in *Carinderia › Stock on hand*, tap **All stock** in the menu: the whole store's stock opens.
11. *Settings* shows set-up only. Everything you used before is there or in a business.
12. Turn the internet off. Go through the menu and sell once: the screens are the same.
13. Turn on only Carinderia: the menu has **Take orders** and **Carinderia**, and Carinderia lists all products.
14. Cash drawer, receipt numbers and the X reading are as before.

Write down the number of each step that isn't right and what you saw.
