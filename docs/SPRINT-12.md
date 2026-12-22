# Sprint 12 — Modules, and Fast food & café

Status: **APPROVED by the owner Dec 22** (all steps in one go, recipes included, one PC test at the end). **BUILT Dec 22**, app 0.24.0 (26); the owner's test is §8.
The research and the plan with the sample screens are Claude Docs linked in the project; this file is what the code follows.
Pricing (Basic / Pro / Pro Max, extra devices) is **not** part of this sprint and is decided after development.
The 30-day question for never-linked installs and what a trial contains also stay as they are today.

## 1. Modules (Step 1)

| Module (feature name) | Screens |
|---|---|
| `store` Grocery, sari-sari, agrivet | Sell |
| `food` Carinderia | Carinderia, open orders |
| `fastfood` Fast food & café | Fast order, Ready list, Menu board |
| `eservices` E-wallet, load and bills | E-wallet & bills |
| `recipes` Recipes and ingredients | Recipes (needs `food` or `fastfood`) |

Three questions decide whether a module works on a device, all answered offline:
1. **Bought?** The account's plan, plus the account's own added or removed modules (`platform.account_modules`; an added one may
   have an end date). Never linked = everything.
2. **Allowed in this store?** The portal page *Stores and modules* (`platform.store_modules`). No row = on.
3. **Sold here?** The device's own answer to *What does this store sell?* (business setting `modules`, per store).

1 and 2 travel in the signed licence as optional fields that older apps ignore.

Rules:
- **An update never switches off Sell.** A licence that says nothing about `store` allows it, and a store that never answered
  question 3 works as before: Sell on, Carinderia as it was, Fast food off.
- At least one selling module (`store`, `food`, `fastfood`) stays on, on the portal and on the device.
- Switching off hides the screens and refuses **new** sales of that kind. Open orders can still be paid, old records stay
  viewable and exportable, nothing is deleted. The device won't switch Carinderia off while orders are open.
- Server commands: `tm-admin.sh account add-module|remove-module|modules`.

## 2. Fast order (Step 2)

- **Menu board**: the owner's categories and tiles, in the owner's order (business setting `fastfood`). Tiles never re-sort;
  a sold-out item stays in its place, greyed. Only someone with *Food service settings* can arrange it.
- Items on the board are left out of the Carinderia order screen while both modules are on.
- **Pay first.** The checkout writes, in one transaction: the sale, the order (already paid), the kitchen ticket per station.
  The kitchen ticket prints by itself (switch: *Print kitchen tickets*, on by default).
- **Order number** `A27`: the device's letter (setting on the device, default A; B on a device that joined an account) + the
  device's daily order count, shared with Carinderia open orders so one number is never called twice. Printed large on the
  receipt and the ticket. It is **not** the invoice number and doesn't touch that series.
- Voiding a fast order's sale takes it off the ready list; the app says which order to stop in the kitchen.

## 3. Sizes and meals (Step 3)

- A **size** is a selling unit of a menu item with its own price (`SMALL`, `MEDIUM`, `LARGE` or the owner's own names), set on
  the item's *Sizes* panel. An item with sizes is sold only by size; its tile shows the lowest price.
- **Changes and extras** are the add-on groups that Carinderia already has ("No onion", "Extra cheese").
- A **meal** (`MealOffer`) has parts (side, drink), each with choices, a price inside the meal, and optionally a larger size and
  price for the upsized meal. Meal price = item + parts, so each part keeps its own product, VAT, stock and recipe. The sale line
  records the meal's name for the report and the receipt.
- One panel for everything, any order. Tapping an item in the order opens the same panel with its choices.

## 4. Ready list and reports (Step 4)

- Preparing → Ready → Claimed, with Undo. Late = more than *N* minutes in Preparing (default 10), shown as the word LATE and red.
- The list is per device (devices in one store don't share data without internet).
- Reports: Late orders, Best sellers by size, Meals sold.

## 5. Recipes and ingredients (Step 5) — design defaults chosen while building

| Question | Default |
|---|---|
| What is an ingredient? | Any **stock** product (cups, beans, buns). It is received, counted and costed on the screens that exist |
| What has a recipe? | Any **menu** item, and each size can have its own; a size without one uses the item's recipe |
| When does stock go out? | When the sale is paid, in the same transaction, as stock movements of type *Ingredient* tied to the sale |
| Not enough on hand? | The sale still goes through and the stock goes negative, as with every product today |
| Void | Puts the ingredients back |
| Return / refund | Does **not** put them back: the food was already made. Record leftovers as an adjustment |
| "No onion", extras | A note doesn't change what is deducted; an extra that is its own menu product uses its own recipe |
| Cost and profit | The ingredients' average cost becomes the item's cost on the sale line, so profit reports are right |
| Reports | Ingredients used; Food cost by item (cost per serving, price, margin) |

## 6. Not in this sprint
Kitchen screen, pickup screen, loyalty card, QR ordering, prices and plans.

Known limits: the menu board, meals and recipes are set per device database and go **up** to the cloud; they don't come down to the
store's other devices yet (the same as Carinderia settings today).

## 7. As built

- Fast orders use the Sell till's own payment, SC/PWD, hold and customer code (`TillViewModel.Fast.cs`), so totals, series, drawer and
  X/Z are one system. `ItemPicker` (Application) holds the choices panel's logic and is tested without a screen.
- No service charge and no automatic container charge on fast orders. Sizes are listed from the lowest price up.
- A size must be tapped when an item has more than one. A side and a drink are picked by themselves (the first one available).
- SC/PWD take-out: ticking a meal ticks its side and drink. Each of them counts toward the items per person (3 by default, Changes and
  extras › Bill-out); an extra such as cheese doesn't. The owner confirmed this rule on Dec 23; it stays on the list for the tax practitioner.
- Ingredient amounts can be typed in G for a product kept in KG, and in ML for one kept in L.
- Held fast orders open on the fast order screen only, other held carts on Sell or Carinderia.
- The screens compile for the app but have not been run on Windows or the Z108 yet: that is what §8 is for.

## 8. Test checklist (all steps, once)

Take a backup first (*Settings › Backup*). Steps A to F need only the PC. G needs the server and can wait.

### A. Start
1. Get the branch and build:
   ```powershell
   git fetch origin
   git checkout claude/project-thread-9q6fbe
   git pull
   dotnet build src/Clients/UniversalPOS.App -f net10.0-windows10.0.19041.0
   ```
   Start the app. It shows **0.24.0**, and Sell and Carinderia are as before.
2. *Settings › What does this store sell?*: switch on **Fast food and café**, Save. **Fast food & café** appears in the menu.
3. Switch off E-wallet, Save: its menu item goes away. Switch it on again: it is back with its records.

### B. Set up (Fast food & café › Set up)
4. *Menu items*: add Cheeseburger ₱99, Fries ₱45, Cola ₱40 and Iced coffee ₱80, type **Menu item**. Give them categories (Burgers, Sides, Drinks).
5. *Sizes*: Iced coffee: Medium 80, Large 95. Cola: Regular 40, Large 55. Save each.
6. *Changes and extras*: add a group "Changes", pick at least 0, at most 3, with "No onions" (no product) and "Extra cheese" (a product
   of ₱15). Offer it with Burgers. Save.
7. *Meals*: Add a meal "Burger meal", offered with Burgers. Side: Fries ₱35. Drink: Cola Regular ₱25, large meal Large ₱40. Save.
8. *Menu board*: move categories and items around, Save. The order screen shows exactly your order.

### C. Order and pay
9. Open a shift, then sell one Fries: tap Fries, Pay, Exact, Complete. The receipt shows a large order number (A1 or the next one) and the
   kitchen ticket prints or shows **without another tap**.
10. Tap Cheeseburger, "Burger meal", "No onions", "Add to order": 4 taps, ₱159.00.
11. Tap that item in the order, change to "Burger meal (Large)", Save changes: ₱174.00, and "No onions" is still there.
12. Tap Iced coffee and "Add to order" without a size: it asks for the size. Choose Large: ₱95.00.
13. Hold the order, take another one, then *More… › Held orders › Continue*: nothing is lost.
14. *Set up › Sold out today*: switch Fries off. On the board Fries is greyed **in the same place**, and the meal is no longer offered. Switch it on again.
15. Take-out, one Burger meal, *Discount › SC / PWD*, then tap the meal and **SC/PWD item**: the discount covers burger, fries and cola.
16. Make the window narrow (or use the phone or Z108): the order folds into a bar with the total and Pay. Tap the bar to see the items.

### D. Ready list
17. The paid orders are under *Preparing*. Tap **Mark ready**, then **Claimed**, then **Undo**.
18. Set *An order is late after* to 1 minute, pay an order and wait: it turns red and says **LATE**. Put it back to 10.
19. *Sales*: void a fast order that is still preparing. The app names the order to stop, and it is off the ready list.

### E. Recipes
20. Add stock products Coffee beans (KG) and Cup (PC) and receive 1 KG at ₱800 and 50 cups at ₱3.
21. *Recipes*, Iced coffee "All sizes": beans 18 G, cup 1 PC. It says about ₱17.40 a serving. Give Large its own recipe with 24 G and 1 cup.
22. Sell one Medium and one Large: stock of beans goes down 0.042 KG and cups by 2.
23. Void that sale: both are back.

### F. Reports and what must not change
24. *Reports*, group Food: late orders, best sellers by size, meals sold, ingredients used, food cost. They match what you sold.
25. Do an X reading: fast orders are in the same totals and the receipt numbers have no gap.
26. A normal sale on Sell and an open order on Carinderia work as before. If you give a Carinderia dish sizes, it asks for the size.

### G. Portal and server (when you update the server)
27. Update the server as in `SPRINT-11.md` §8 Step 1, with `BRANCH=claude/project-thread-9q6fbe`.
28. Portal › **Stores and modules**: switch Fast food off for the store. After Sync now, the menu item is gone on the PC. Switch it on: it is back.
29. `tm-admin.sh account modules --business <CODE>` lists what the account has.

Write down the number of each step that isn't right and what you saw.
