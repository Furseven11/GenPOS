# Sprint 12 — Modules, and Fast food & café

Status: **APPROVED by the owner Dec 22** (all steps in one go, recipes included, one PC test at the end). App 0.24.0 (26).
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
2. **Allowed in this store?** The portal page *Stores & modules* (`platform.store_modules`). No row = on.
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
