# Sprint 08e — Carinderia and restaurant (food service) POS

Goal: TindahanMate POS can run a **carinderia / turo-turo**, a **canteen or eatery**, and a **small restaurant or
restobar**, fully offline, on the same app and the same device: today's ulam with servings that sell out, half orders
and extra rice, set meals, dine-in / take-out / delivery, tables with open orders, kitchen tickets, bill-out, split
bills, service charge, and SC/PWD discounts the way they work for food.

Asked for by the owner on Dec 14, 2026 ("Carenderia or Restaurant POS … gather all possible data online … guided
process"). **Approved Dec 14, 2026 with the owner's answers (§5).** Planned as app **0.13.0 (13)**, migration `S8e_FoodService`, permissions catalogue **v10**. Built in
**four guided steps**; each step is built, then tested on the PC by the owner, before the next one starts.
Sprint 09 (backup/restore) follows.

## 1. What we found (research, Dec 14, 2026)

**How a carinderia sells.** The day's ulam is cooked in the morning in batches and sold per serving (full order,
half order), with rice sold separately (plain, extra, half rice, garlic rice) or bundled in a set meal ("ulam + rice
+ drink"). Popular dishes run out ("ubos na"); what's left at closing is carried over, eaten by staff, repurposed
(e.g. fried fish into sarciado) or thrown away. Take-out adds a container/plastic charge. Customers often pay as they
take the food (turo-turo) or after eating; regulars run a tab (already covered by utang, Sprint 05b). Cost per serving
and waste decide the profit.

**What restaurant POS apps in the Philippines offer** (Loyverse, UTAK, StoreHub, Mosaic, TouchBistro, Waiterio, eZee,
Poster and others): open tickets per table, table map with status, dine-in / take-out / delivery as an order type,
modifiers and add-ons (spice level, with/without bagoong, sizes), set meals, notes per item, kitchen order tickets
routed per station (kitchen, bar), kitchen display screens, split and merge bills, transfer table, service charge,
tips, SC/PWD handling, GrabFood/foodpanda order recording or integration, recipe/ingredient costing, waste tracking,
offline selling that syncs later. Kitchen screens on separate devices and QR table ordering need a network between
devices or the internet; printed kitchen tickets work fully offline.

**BIR and discount rules that apply to food** (research, not legal advice; the questions are added to COMPLIANCE-PH.md):

- **SC (RA 9994) and PWD (RA 10754)**: 20 % discount and VAT exemption on food in restaurants, for the beneficiary's
  **exclusive** consumption. Computation: price ÷ 1.12 removes VAT, then 20 % off the VAT-exempt price
  (₱500 → ₱446.43 → discount ₱89.29 → ₱357.14). No double discount with promos.
- **Group meals**: only the beneficiary's share gets the discount. Common practice is **pro-rata**: shared food ÷
  number of diners × number of SC/PWD diners; individual dishes the beneficiary ordered get the full discount.
  DOJ Opinion No. 45, s. 2024: a meal clearly for one PWD's exclusive use gets the discount on the whole amount.
- **Take-out / delivery / phone orders (RMC 71-2022)**: the discount is limited to about one single-serving meal with a
  beverage for the beneficiary (the most expensive, biggest single-serving meal); not on the delivery fee.
- **Records**: SC sales book and PWD sales book (name, ID number, TIN if any, invoice number, gross sale, discount,
  VAT exemption), the beneficiary's **signature**; we already keep beneficiary records (Sprint 06).
- **Service charge (RA 11360)**: if charged, **100 % goes to covered staff** (not managers), paid out at least twice
  a month. Whether it is part of VATable sales and whether it is computed before or after the SC/PWD discount differs
  between sources, so both are **settings** with a question for the tax practitioner. Show it as its own line.
- **Order slips, bills and kitchen tickets are not invoices**: they must say so in bold at the bottom
  ("THIS DOCUMENT IS NOT VALID FOR CLAIM OF INPUT TAX"). The invoice is issued only at payment, from the terminal's
  invoice series, as today. Cancelled kitchen items must be traceable (audit trail).

Sources: respicio.ph commentaries on restaurant SC computation and service charges; PNA/Inquirer/Philstar on DOJ
Opinion 45-2024 (PWD group meals); RMC 71-2022 summaries; Loyverse restaurant page; HashMicro, klikit and StoreHub
Philippine POS reviews; Dineplan BIR compliance checklist.

## 2. What we will build (4 guided steps)

### Step 1 — Carinderia counter (turo-turo) · app 0.13.0

A carinderia has **no table numbers**: the customer points at the ulam they want, says **dine-in or take-out
(pack)**, and pays right away. Step 1 is built for exactly that.

- **Food service mode** (Settings › Business type, per store): turns on the food screens below; off = sari-sari store
  as today. Both can be on (a store with a small eatery).
- **Order type** on every sale: **Dine-in / Take-out** (and Delivery from Step 4), two big buttons on Sell; default
  per store. Printed on the receipt and counted in reports and X/Z. Pay right away, as a normal sale.
- **Menu items**: a product kind "Menu item" with selling units **ORDER, HALF ORDER, CUP, PLATE, BOWL, SLICE, STICK,
  PIECE** (new built-in units, each with its own price, using the existing units and prices). Menu items **don't track
  stock** (no cooking batches or recipes, owner's choice). SC/PWD 20 % qualified is on by default for menu items.
- **Available / sold out**: the owner adds the menu once, then ticks each item **available** or **sold out** (a quick
  "Today's menu" list, and a long-press on a Sell tile). Sold-out tiles are greyed with **SOLD OUT** and can't be
  sold. The Sell tile grid gets a **Menu** chip that shows only available items.
- **Add-ons** (modifiers): groups attached to menu items, e.g. *Rice* (Plain ₱15, Half ₱8, Garlic ₱20, Extra), *Sauce*,
  *Spice level* (free), *Sabaw* (free). Required or optional, one or many. Priced add-ons become their own receipt
  lines under the item; free ones print as notes. Free-text item notes too ("walang sibuyas").
- **Set meals / combos**: a fixed price for ulam + rice + drink, with choices (e.g. *any ₱60 ulam*). Each component is
  kept on the sale for reports.
- **Take-out container charge**: an add-on product suggested automatically on take-out (configurable, off by default).

### Step 2 — Open orders, optional tables, kitchen tickets · app 0.13.1

For eateries and restaurants that serve first and bill later. **Tables are optional** (off by default); an order can
be opened by name or number instead.

- **Areas and tables** (Settings › Tables): areas (Indoor, Al fresco, 2nd floor), tables with names and seats.
  A **Tables** screen shows a map/grid with colours: free, ordering, served, bill printed; minutes open; guest count.
- **Open orders**: open an order on a table, or a take-out/counter order by **name or number** ("#23 Juan"), with guest
  count and server name. Add items at any time; orders stay open across app restarts. An open order is not a sale and
  never uses an invoice number until it is paid.
- **Kitchen tickets**: **Send to kitchen** prints only the items not yet sent, with notes and add-ons, big text, table
  and server, time. **Stations**: each category goes to a station (Kitchen, Grill, Drinks/Bar) and each station to a
  printer (the existing LAN/Wi-Fi or Bluetooth printer settings, several printers allowed). **Kitchen tickets are
  optional** (off by default); with no kitchen printer they print on the receipt printer. Ticket footer: "KITCHEN ORDER — NOT AN INVOICE".
- **Cancel a sent item**: needs a reason and a manager (approval as today); prints a **CANCEL** ticket to the station;
  kept in the audit trail and a kitchen-void report.
- **Move / merge**: transfer an order to another table, merge two tables, move items between orders.

### Step 3 — Bill-out, split bill, service charge, SC/PWD for groups · app 0.13.2

- **Print bill**: a bill (order slip) with items, add-ons, service charge, totals and the footer
  "THIS DOCUMENT IS NOT VALID FOR CLAIM OF INPUT TAX". Marks the table "bill printed". Reprints marked BILL REPRINT.
- **Pay**: opens the normal payment screen (cash, GCash, card, charge to account…); the invoice/receipt is the usual
  sales document from the terminal's series, with the order type and table on it.
- **Split bill**: by item (drag items to Bill 1 / Bill 2 …), **equally by N**, or by amount; each part is its own
  sale with its own number. Partial payments on one table are allowed.
- **Service charge**: setting, **off by default**. When on: the **owner sets the percent**, which order types (default dine-in
  only), VAT treatment and SC/PWD order are settings. Printed as its own line; reports show service charge collected
  and the amount to distribute to staff (RA 11360), per pay period.
- **SC/PWD for groups**: several beneficiaries on one bill (Sprint 06 allows one; this raises it, each with name, ID,
  signature line). Two ways, chosen at the till: **pro-rata** (diners count and SC/PWD count: bill ÷ diners ×
  beneficiaries, VAT removed then 20 %) or **pick items** (tick what each beneficiary ate). Take-out/delivery orders
  follow the configurable **single-meal cap** (RMC 71-2022). SC and PWD sales books get the food lines.
- **Tips** (optional): recorded as a separate non-sale line in the drawer and shown in the shift report, so the cash
  count still balances. Off by default.

### Step 4 — Delivery apps and food reports · app 0.13.3

- **Delivery channels** (GrabFood, foodpanda, own rider, Facebook/Messenger orders): each with an optional **own price
  list** (delivery-app prices are usually higher), a **commission %**, and its payment method (paid by the app, the
  order ID as reference). Orders are typed in by hand: **no connection to Grab or foodpanda** (their APIs need partner
  contracts; free tools only).
- **Reports**: sales by order type, channel, table, server and hour; average bill and guests (covers); best and worst
  dishes; sold-out times; service charge to distribute;
  kitchen cancels; delivery commissions. X/Z-readings get the order-type and service-charge lines.

### Not in this sprint (later, if wanted)

- **Recipes / ingredient costing** (deduct pork, soy sauce, vinegar per serving of adobo). Step 1 has no recipes:
  menu prices are entered by the owner; ingredient-level costing can be its own sprint.
- **Kitchen display screen on another device, waiters' phones, QR ordering at the table**: these need devices to talk
  to each other. With no internet that needs **store-local Wi-Fi sync**, which is still an open decision in CLAUDE.md
  §6. Until then one device (the till) takes the orders and the kitchen gets printed tickets.
- **Customer display** on the Z108's 2.6" screen: after the ZCS SDK arrives.
- **Reservations, loyalty, online ordering page**: server track (Phase 6+).

## 3. Rules and design

- New tables: `menu_modifier_groups`, `menu_modifiers`, `product_modifier_groups`, `combo_components`,
  `dining_areas`, `dining_tables`, `open_orders`, `open_order_lines` (with add-ons, notes, sent/cancelled state,
  station), `kitchen_tickets`, `delivery_channels`; sales get `order_type`, `table_name`, `guest_count`,
  `server_user_id`, `channel_id`, `service_charge_amount`; sale lines get `parent_line_number` (add-ons and combo
  parts). Multiple beneficiaries per sale: `sale_beneficiaries` rows. UUIDv7, tenant/branch/terminal/user on every
  row, written with the `sync_outbox` row in one transaction.
- Open orders are **mutable working documents** (like held carts) until paid; every change to a **sent** item is an
  append-only event (sent, cancelled with reason and approver). Paying turns them into an immutable sale, as now.
- Menu items have stock tracking off; availability is a per-store flag (`menu_availability`: product, branch,
  available, changed by/at), not a stock movement.
- Prices, add-on prices, service charge, container charge, delivery commissions, single-meal cap and SC/PWD group
  method are **versioned settings**, never constants.
- Permissions v10: `food.orders` (open/add/send, cashiers and servers), `food.cancel_sent` (manager, approval),
  `food.split_merge`, `food.menu_availability` (tick available / sold out), `food.settings` (tables, stations, modifiers,
  channels, service charge). New role **Server** (waiter): orders only, no payment.
- Printed bill/kitchen wording comes from the Application layer (the App must not contain the word for BIR invoices;
  see the compliance guard test).
- Changelog: **minor** (new business features; the invoice series, grand total and e-journal are unchanged except for
  the new service-charge and order-type fields on the document, which the tax practitioner should confirm).

## 4. Tasks

- [x] 1. Step 1 — carinderia counter (built Dec 14, app 0.13.0; PC test pending): food mode, order type, menu units, available/sold out, add-ons, set meals,
  container charge; tests; PC test by the owner.
- [x] 2. Step 2 — open orders (no tables), kitchen stations and tickets, cancel with approval, move/merge (built Dec 20,
  app 0.18.0; PC test pending); PC test.
- [x] 3. Step 3 — bill-out, payment, split bill, service charge, SC/PWD for groups, tips (built Dec 21, app 0.19.0;
  PC test passed Dec 21); PC test.
- [x] 4. Step 4 — delivery channels and food reports, X/Z lines (built Dec 21, app 0.20.0; PC test pending); PC test.
- [x] 5. Docs (DATABASE, COMPLIANCE-PH questions, CHANGELOG minor per step), CI green after each step.
- [ ] 6. Android phone / Z108 run (printer and kitchen ticket on the device).

## 5. Owner's answers (Dec 14, 2026)

1. **Carinderia first.** Carinderias don't use table numbers: customers point at the food, dine in or take out
   (pack), then pay. Step 1 is built that way; tables are optional in Step 2.
2. **Service charge off by default**; when on, the owner sets the percent.
3. **SC/PWD for groups: default** (pro-rata, pick items as the other choice; single-meal cap for take-out).
4. **Kitchen tickets: include, but optional.**
5. **Keep it simple:** no recipes or cooking batches. The owner adds the menu and ticks items available or sold out.
6. **Delivery apps: default** (typed in by hand, own price list and commission).

### The questions as asked

1. **Which business first?** Default: **Step 1 carinderia counter first**, then tables and kitchen (Steps 2–4).
   If you only need the carinderia, we can stop after Step 1 (and 4's reports).
2. **Service charge.** Default: **off**; when switched on, 10 % on dine-in only, counted as VATable and computed
   before the SC/PWD discount (both settings; tax practitioner to confirm).
3. **SC/PWD for a group.** Default: **pro-rata** by number of diners, with **pick items** as the other choice;
   take-out/delivery limited to one single-serving meal + drink per beneficiary.
4. **Kitchen.** Default: **printed kitchen tickets**, one printer per station if you have them, otherwise on the receipt
   printer. Do you have (or plan) a separate kitchen printer? A kitchen screen on another device waits for store-local
   Wi-Fi sync.
5. **Leftovers and cost.** Default: track **servings per batch with batch cost** (cost per serving, waste report);
   ingredient recipes later.
6. **Delivery apps.** Default: **record GrabFood/foodpanda orders by hand** with their own price list and commission %.

## 6. Step 1 as built (Dec 14, 2026, app 0.13.0 (13))

Changes from the plan, all small:
- Food service is one switch for the business (food settings in `business_settings` key `food`); availability is per
  store. Sold-out is ticked on the **Today's menu** screen (no long-press on Sell tiles).
- New units ORDER, HALF, PLATE, BOWL, GLASS (CUP, SLICE, STICK and PIECE already existed).
- **Set meals** are menu items with a required add-on group (e.g. "Drink", min 1, max 1, choices at ₱0 or extra), so
  no separate combo table. Each picked part is its own sale line pointing at the meal (`parent_line_number`).
- Free add-on choices (no product) are joined into the dish's note. The min-picks rule is checked on Sell; the server
  side checks the group, the item, the choice and the max picks.
- Order type lines in the X/Z readings and food reports move to Step 4.

### PC test for the owner (Step 1)

1. Install or run 0.13.0. Sign in as the owner. Settings › **Carinderia and restaurant** › **Food service, add-ons and set meals**: switch
   food service on, default order type Dine-in, Save.
2. Products › New: make 3 dishes with type **Menu item**, unit **ORDER** (e.g. Adobo ₱60, Sinigang ₱70, Pinakbet ₱50),
   one in a category "Ulam". Make "Plain rice" (₱15, unit ORDER), "Garlic rice" (₱20), "Iced tea" (₱25) as menu
   items too, and a normal product "Take-out container" (₱5).
3. Back in that screen, add a group **Rice** (min 0, max 1) with choices Plain rice (SKU) and Garlic rice (SKU), attached to
   the category "Ulam". Add a group **Spice level** (min 0, max 1) with choices "Mild" and "Spicy" (no SKU). Set the
   take-out container to its SKU. Save.
4. Sell: tap **Dine-in**, tap the **Menu** chip, tap Adobo: the add-on picker opens. Pick Plain rice and Spicy, type
   "walang sibuyas", Add. The cart shows Adobo with "+ Plain rice" under it and the note. Pay cash: the receipt shows
   DINE-IN, "+ Plain rice" and "* Spicy, walang sibuyas".
5. Tap **Take-out**, sell Sinigang: the container line is added once. Remove it, add another dish: it stays removed.
6. Settings › **Today's menu (available / sold out)**: switch Pinakbet off. On Sell it shows SOLD OUT and can't be added; the Menu chip hides
   it. Tap **All available**: it comes back.
7. Sign in as a cashier: Today's menu works; the food service settings button is not shown.
8. On a phone (narrow screen), check Sell's Dine-in/Take-out buttons and the add-on picker fit.

## 7. Step 2 as built (Dec 20, 2026, app 0.18.0 (18))

App versions now follow the app's own numbering: Step 2 = **0.18.0**, Step 3 = 0.19.0, Step 4 = 0.20.0. Migration
**`S8e2_OpenOrders`**, permissions catalogue **v12**.

Changes from the plan:
- **No tables, areas or table map** (owner, Dec 14: carinderias don't use table numbers). An open order is kept by
  **number and an optional name** ("#3 Juan"); the name box can hold "Table 3" for a store that wants it. Numbers count
  per device and day. Tables can be added later if asked.
- **Open orders** live in `open_orders` with their lines as JSON (a working document like a held cart, written with
  its `sync_outbox` row). Every send and cancel is an append-only row in `kitchen_tickets`. An order uses no sales or
  invoice number until it is paid; paying goes through the normal checkout, which closes the order (status Paid, sale
  id) **in the same transaction** as the sale. The checkout refuses a cart that differs from the saved order.
- **Kitchen tickets are optional** (off by default). Stations (Kitchen, Grill, Drinks…) are optional too: each has
  categories; items in no station go to the first one; with no stations everything prints one "Kitchen" ticket.
  Which printer a station uses is a **device setting**: empty = the receipt printer, or a LAN/Wi-Fi printer's IP.
  (A second Bluetooth printer per station is not offered yet.) With no printer the ticket is shown on screen.
- Ticket footer: "KITCHEN ORDER - NOT AN INVOICE" and "THIS DOCUMENT IS NOT VALID FOR CLAIM OF INPUT TAX".
- A **sent item can't be changed or removed**: Cancel item asks how many and why, needs `food.cancel_sent`
  (managers; cashiers get a manager approval) and prints a CANCEL ticket with the reason and approver. Its add-ons are
  cancelled in the same share. Price and discount of a sent item may still change.
- A dish ticked sold out **after** it was ordered stays on the order and can be paid.
- No new **Server** role yet: an owner can make one in Roles with `food.orders` (and without `sales.sell` it can't
  take payment). New keys: `food.orders` (Manager, Cashier), `food.cancel_sent` (Manager), `food.split_merge`
  (Manager, Cashier). Upgraded devices grant them to the built-in roles once.
- SC/PWD details are not stored on an open order (personal data); they are entered at payment as today.

### PC test for the owner (Step 2)

1. Install or run 0.18.0. Sign in as the owner. Settings › **Carinderia and restaurant**: food service on. Under
   **Open orders and kitchen tickets**, switch **Print kitchen tickets** on. Tap **Add a station** twice: "Kitchen"
   ticking your ulam category, "Drinks" ticking your drinks category. Leave the printer boxes empty. Save.
2. Sell: tap Adobo (pick rice), add an Iced tea. Tap **Save order**, type "Juan", guests 2. The cart shows
   "Order #1 Juan" and each line says "Not sent yet".
3. Tap **Send to kitchen**. With only a preview printer, the **Kitchen ticket** panel shows two tickets: KITCHEN
   (adobo with "+ Plain rice" and the note) and DRINKS (iced tea), each with ORDER #1 Juan, DINE-IN, the time and the
   NOT AN INVOICE footer. The lines now say "Sent to kitchen HH:mm".
4. Tap the adobo line: **−** and **+** are refused with a message, and Remove is replaced by **Cancel item**. Add
   another Iced tea and tap Send to kitchen: only the new tea prints, as ticket 2.
5. Tap **Put away**: the till clears. Start a take-out sale for another customer and Save order without a name: it is
   #2. Tap **Orders**: both are listed with time open, items, "not sent" count and total. Open #1 Juan again.
6. Sign in as a cashier, open #1, tap the adobo, **Cancel item**, reason "changed mind": a manager PIN is asked;
   then a CANCEL ticket shows with the reason and the manager's name, and the adobo and its rice leave the cart.
7. On #1, select the iced tea › **Move to another order** › #2: it moves. Then **More… › Merge another order into this
   one** › #2: #2 disappears from Orders and its items join #1.
8. **Pay** #1 as usual (cash): the receipt shows DINE-IN and the items; Orders no longer lists it. Sales shows one
   sale. In Settings › Today's menu, tick Adobo sold out, open another order with adobo saved earlier: it can still
   be paid.
9. **More… › Cancel this order** on an order with sent items asks for a reason and a manager, and prints CANCEL tickets.
10. Optional with a LAN kitchen printer: type its IP in the station's printer box and Send again: the ticket prints
    there; turn the printer off and Send: the ticket shows on screen with a "did not respond" message.
11. On a phone (narrow screen), check the Save order / Send to kitchen / Put away / More buttons wrap and the Orders list
    fits.

## 8. Step 3 as built (Dec 21, 2026, app 0.19.0 (19))

Migration **`S8e3_BillSplitGroups`** (`sale_beneficiaries` table; `sales.special_split`, `sales.special_diners`;
`sale_lines.special_share`). No new permission. Changes from the plan:

- **Bill**: on an open order, **Bill** (or More… › Print bill) saves the order and prints a bill with the items,
  add-ons, notes, discounts, SC/PWD (when entered), service charge and AMOUNT DUE. The first print says **BILL**,
  later ones **BILL REPRINT**; the order shows "bill printed". The footer says "BILL - NOT AN INVOICE" and "THIS
  DOCUMENT IS NOT VALID FOR CLAIM OF INPUT TAX". A bill uses no series number. With no receipt printer it is shown on
  screen.
- **Split bill by item**: **Split bill** lists the order's items; tap + (or All) on what this person pays, then **Pay
  this bill**. Each bill is its own sale with its own number. Add-ons go with their item in the same share. The rest
  stays on the order (Orders shows "₱… paid") until the last bill closes it. A ₱ sale discount or a ₱ line discount
  can't be split (use % or pay it on one bill); items with a part paid can't be moved or merged.
- **Equal / by amount**: **changed from the plan**. Splitting one dish into thirds would need fractional servings on
  the sales document, so "split equally" is a helper on the payment screen: it shows each person's share and puts it in
  the amount box; each person's payment is added with *Add payment* (one sale, several payments). To give each person
  their own receipt, split by item instead.
- **Service charge** (off by default): the owner sets the %, which order types pay it (default dine-in) and whether
  it is worked out before (default) or after the SC/PWD discount. It is a line on the sale from the built-in
  **SVCCHG "Service charge"** product (created when switched on; not SC/PWD-qualified, not returnable, VATable by
  default: its tax category on the Products screen is the VAT treatment). It takes no sale or special discount. The
  report of service charge to distribute (RA 11360) comes in Step 4.
- **SC/PWD for groups** (food service only): after the first beneficiary the till asks **Eating alone** (whole bill,
  as before), **Group: share by number of diners (pro-rata)** (asks the diners; qualified items get the discount on
  beneficiaries ÷ diners of their amount, the rest stays VATable), or **Group: tick what each one ate** (select a line ›
  *SC/PWD item*, pick the person and how many). **+ Person** adds more seniors/PWDs (same discount type on one bill;
  a bill with SC and PWD together: split it by item). Each beneficiary gets a row in `sale_beneficiaries` with their
  part, the SC/PWD register lists one row per person, and the receipt prints each name, ID, discount and signature
  line. Group bills take no BNPC discount.
- **Take-out and delivery SC/PWD**: the items must be ticked, at most **3 per person** by default (setting; 0 = no
  limit), the single-meal rule (RMC 71-2022).
- **Cash tips** (off by default): a tip box on the payment screen; the tip comes out of the cash handed over, so the
  sale's change is right, and goes in the drawer as a **Cash in · Tip** line (not a sale), so the count balances and
  the shift report shows it. Card/e-wallet tips are not recorded.

### PC test for the owner (Step 3)

1. Run 0.19.0. Settings › **Carinderia and restaurant** › **Bill-out**: service charge **10**, dine-in ticked, tips
   on. Save. Products: a new **SVCCHG Service charge** product is listed.
2. Sell (dine-in): 2 Adobo with rice and 1 Iced tea. The total line says "service charge 10% ₱…". Switch to take-out:
   the service charge goes. Back to dine-in, **Save order** "Barkada", guests 3.
3. Tap **Bill**: the bill prints (or shows on screen) with the items, service charge and AMOUNT DUE and the input-tax
   footer. Tap **Bill** again: it says **BILL REPRINT**. Orders shows "bill printed".
4. Tap **Split bill**: + on one Adobo (its rice follows), **Pay this bill**: the payment screen shows that bill's amount
   "(this bill)". Pay cash; the screen says **Next bill**. Tap it: the order comes back with the rest. Split again with
   the iced tea, pay, then pay the rest with **Pay**. Sales shows three sales, each with its own number; Orders no
   longer lists the order.
5. New dine-in order (₱175 or so): **SC / PWD discount**, Lola, an OSCA ID, choose **Group: share by number of diners**,
   type 4. The line shows "SC group: 1 of 4 diners". **+ Person** adds Lolo with another ID: it becomes 2 of 4. Pay:
   the receipt shows "Pro-rata: 2 of 4 diners", both names, IDs, their discount and two signature lines.
6. Another dine-in sale: SC discount, **Group: tick what each one ate**, + Person. Select the adobo › **SC/PWD item** ›
   Lola, 1; the line shows "SC: Lola × 1". Tick the tea for Lolo. Pay: only the ticked items get the discount.
   **BIR records** › SC/PWD register lists one row per person with their own discount.
7. Take-out sale with SC: without ticks it says to tick the items; tick 4 items for one person: refused (limit 3).
8. Payment with tips on: total ₱175, tip **20**, cash 300: change **₱105**. Cash drawer shows a "Cash in · Tip ₱20"
   line and the expected cash includes it. With GCash only, a tip is refused (cash only).
9. On the payment screen tap **Split equally…**, 3: it shows each person's share and fills the amount box; add each
   payment with Add payment.
10. On a phone, check the Bill / Split bill buttons wrap, the split list fits and the tip box shows.

## 9. Step 4 as built (Dec 21, 2026, app 0.20.0 (20))

Migration **`S8e4_DeliveryFoodReports`** (`menu_availability_changes` table; `sales.channel_id`, `channel_name`,
`channel_order_id`, `channel_commission_percent`, `channel_commission`, `guest_count`, `server_user_id`). No new
permission (channels are part of the food settings, `food.settings`). Changes from the plan:

- **Delivery channels** live in the food settings (no separate table): name, **commission %**, **price markup %** with
  **round up to ₱**, **own prices** for listed items (for the item's base unit), the **payment method** the till picks,
  and on/off. A channel price is the item's own price when listed, otherwise the store price plus the markup rounded up
  (e.g. ₱15 + 20 % = ₱18 → ₱20). Quantity breaks don't apply on a channel; add-ons priced by their group keep that
  price. Past sales keep the channel's name and % as they were.
- On Sell, **Delivery** shows when at least one channel is on. It asks the channel (or "No channel": own delivery at
  store prices) and the app's **order number** (optional), shown beside the buttons ("GrabFood #GF-123"), on the bill
  and on the receipt ("Channel"). Tap Delivery again to change it. The container charge now applies to delivery too.
  If the channel has a payment method, the payment screen picks it and puts the order number in as the reference.
- Open delivery orders keep their channel and order number; paying must use the same channel.
- Sales now keep **guests** (from the open order, counted on its first bill only) and the **server** (who opened the
  order; a sale rung up at the till counts for its cashier).
- **Reports › Food** (shown when food service is on): sales by order type (bills, guests, amount, average bill, per
  guest, service charge); delivery channels and commissions (amount, commission, after commission); sales by server;
  sales by hour; best and slowest dishes (menu items with no sale at the bottom; service and container charges left
  out); service charge to distribute by day (RA 11360 note); kitchen cancels (CANCEL tickets with reason and approver);
  sold-out times (from the Today's menu ticks, kept from 0.20.0 on). Tables are not reported (no tables, owner's choice).
- **Carinderia menu item** (owner's request, Dec 21): the sidebar has **Carinderia** between E-wallet & bills and
  Products, shown only when food service is on. It gathers Take orders (Sell), Open orders (opens Sell on the Orders
  panel), Today's menu, Menu items (Products), Food reports (opens Reports on the first food report) and Carinderia
  settings, with today's open orders, sold-out count and the main settings at a glance. Settings › Food service still
  opens the same settings, so food service can be switched on from there.
- **Two tills, one set of tables** (owner's choice A, Dec 21; 0.20.1): **Sell** stays a plain sari-sari till. While food
  service is on it leaves menu items out (tiles, search and category chips) and shows no food buttons, and its sales
  carry no order type. **Carinderia › Take orders** opens the **Carinderia till**: the same screen showing only menu
  items (not sold out) and the food controls (Dine-in / Take-out / Delivery, Orders, Save order, Today's menu, add-ons,
  container charge). Scanning a barcode still works in both tills (e.g. a bottled drink at the carinderia). Sales stay
  in the same `sales` tables, so one invoice series, one grand total and one X/Z per terminal (BIR). Separate tables
  were considered and turned down: no speed gain at store sizes, two sets of reports to keep in sync.
- **Safeguards**: the app refuses a dine-in, take-out or delivery sale while food service is off (checked in the
  Application layer, not only on screen); new index `products (tenant_id, type, category_id)` (migration
  `S8e5_TillTypeIndex`) keeps the menu-only tile list and the till's category chips on an index.
- **X- and Z-readings** get a "BY ORDER TYPE (NO VOIDS)" block: each order type with count and amount, each delivery
  channel with its commission, guests and the service charge. Older readings print as before.

### PC test for the owner (Step 4)

**Passed** on the owner's PC Dec 21, 2026 with 0.20.1 ("tested and done"), Carinderia till included.

1. Run 0.20.1. The sidebar shows **Carinderia** between E-wallet & bills and Products (only while food service is on).
   **Sell** shows only store items, no Dine-in/Take-out, Orders, Save order or Today's menu. **Carinderia › Take orders**
   opens a till titled Carinderia with only menu items and the food buttons; the sidebar keeps Carinderia highlighted.
   Open it: the tiles show open orders, today's menu and the settings summary; each tile opens its screen (Open orders
   opens Sell on the Orders list, Food reports opens Reports on a food report). **Carinderia settings** › **Delivery channels** › Add a delivery channel: GrabFood,
   commission **30**, markup **20**, round up to **5**, payment method GCash (or the e-wallet method you use), and an
   item price for Adobo (e.g. **80**). Save.
2. Sell: **Delivery** now shows. Tap it, pick GrabFood, type order number **GF-123**. The label shows "GrabFood
   #GF-123"; Adobo is ₱80, other items are marked up and rounded (₱15 rice → ₱20). Tap **Dine-in**: store prices again.
3. Back to Delivery › GrabFood, pay: the payment screen picks GCash with GF-123 as the reference. The receipt shows
   DELIVERY and "Channel GrabFood #GF-123".
4. Delivery › **No channel**: store prices, no channel line.
5. Dine-in order for 3 guests (service charge on from Step 3), send to kitchen, cancel one sent item with a reason,
   pay it on two split bills.
6. Today's menu: tick an item **sold out**, wait a few minutes, tick it **available**.
7. **Reports › Food: …**: check each one for today: order types (guests 3 on dine-in), channels (GrabFood amount and
   30 % commission), server, hour, best and slowest dishes, service charge to distribute, kitchen cancels (your reason),
   sold-out times (sold out and available again). Export one to CSV.
8. Cash drawer › X-reading (so far): the "BY ORDER TYPE (NO VOIDS)" block shows dine-in/take-out/delivery, GrabFood with
   its commission, guests and the service charge. Close the shift and take the Z-reading: the same block is there.
9. Settings: switch GrabFood **off**, Save: Delivery disappears from Sell when no channel is on. Switch food service
   off and Save: the Carinderia menu item disappears; switch it back on from Settings › Food service.
10. On a phone, check the Delivery button and channel label wrap on Sell, and the channel card fits in Settings.
