# Sprint 14 — Computers and gadgets

Status: **APPROVED by the owner Dec 23** ("Full computer store module", with the suggested answers). **BUILT Dec 23**, app 0.26.0 (28), on its
own branch on top of 0.25.0. The owner's test is §11. The approved plan is the Claude Doc linked in the project.

A module like Carinderia and Fast food: allowed per account and store, switched on in *What does this store sell?*. It starts off. Off hides the
screens and refuses new records; claims, deposits and lender debts that are still open can always be finished.

## 1. Serial numbers

- A product is set to: no serial numbers, a serial per unit, one IMEI, or two IMEIs. Most accessories need none.
- Units are scanned on delivery (or later), on a transfer, on the sale and on a return. One scan on Sell adds a known unit to the cart.
- A sale needs a serial for every unit. One the store never recorded still sells and is listed under *Only units to check*.
- The same serial sold twice by two offline devices can't be prevented. It is flagged after sync, on the devices and the portal.
- *Serial numbers* shows where a unit came from, its sale, warranty and claims. Asking the other stores needs internet.

## 2. Warranty and claims

- Replacement days, warranty months and who handles claims, per category or per product. Blank on a product means the category's terms; 0 means none.
- The sale keeps the terms of that day and the receipt prints them.
- A claim is a job order with a slip. It needs the receipt or the warranty card, not both. Its age shows, and it is marked after 30 days.
- Replacing a unit needs `jobs.replace` (manager). There is no sale and no money: the new unit leaves the stock and keeps the first warranty dates.
  The bad unit stays on the job until it is settled with the supplier.

## 3. Quotations and PC builds

- Parts by slot, an assembly fee, notes and a date the prices hold until. Printed as *PRICE QUOTATION ONLY, NOT A SALE*.
- *Sell at the till* puts the parts on the cart at the quoted prices, up to the quoted quantity. After the date, today's prices apply.
- A build can be kept as a ready-made package. No check yet if the parts fit each other.

## 4. Reservations and pre-orders

- A deposit through the cash drawer or another payment method, with a DEP slip that says it is a deposit and prints the store's cancellation rule.
- The till warns when stock is reserved for customers. A pre-order holds nothing until the item is here.
- At pick-up the whole deposit is used first and the customer pays the rest. A voided pick-up gives the deposit back to the reservation.
- Giving money back or keeping a deposit needs `reservations.refund` (manager).

## 5. Installments

- A payment method with the lender, months and approval code. One lender per sale. A downpayment is any other payment on the same sale.
- *Installments* lists what each lender still owes; record what they paid and the fee they kept. The app has no connection to any bank.

## 6. Repairs

- The same job order for things bought elsewhere: what came with it, the problem, parts and labor, then *Bill* at the till. Parts leave stock with the sale.

## 7. Salesperson and reports

- *Sold by* on Sell tags the items; the setup can ask before every payment.
- Reports: sales per salesperson, open claims and their age, deposits held, what lenders owe, serials to check. Portal: *Reports › Computers &
  gadgets*, with a serial search over all stores. Managing them on the portal: docs/SPRINT-38.md.

## 8. Setup

*Computers & gadgets › Setup*: lenders, PC parts, days a quotation and a reservation hold, the deposit rule, and asking who sold the items.
The service items *PC assembly* and *Repair labor* are added to Products the first time they are used; set their usual price there.

Cashiers may make quotations, take deposits and take in jobs. Owner, admin and manager also do refunds, swaps, serial corrections and lender payments.

## 9. How it is built

- Records with append-only entries (Domain `Gadgets`); status and balances are worked out from the entries, so every device and the server agree
  in any order. Each change, its stock, outbox event and audit are one transaction.
- A swap is a stock movement `WarrantyOut`; a unit back from the supplier is `WarrantyIn`. The serial record is separate from the stock ledger, so
  a missing scan never blocks stock.
- The server files the events in `sync.store_events`; `GET /api/sync/pull/store` gives each device its own store's records.
- No new NuGet packages. Permissions `serials.manage`, `quotes.manage`, `reservations.manage`, `reservations.refund`, `jobs.manage`,
  `jobs.replace`, `installments.manage`.

## 10. Limits in this version

- Not included: parts compatibility check, trade-in, loyalty points, online-store orders, digital codes, exchange with a price difference (return
  and sell again).
- The product CSV has no serial, specs or warranty columns yet.
- The screens compile for the app but have not been run on Windows or the Z108 yet: that is what §11 is for.

## 11. Test checklist (once)

Use test data and take a backup first. One device is enough for A to I; J needs the server and a second counter.

### A. Update and switch on
1. Update the **server first**, as in `SPRINT-11.md` §8 Step 1, with `BRANCH=claude/project-thread-ud8fw7`.
2. On the PC:
   ```powershell
   git fetch origin
   git checkout claude/project-thread-ud8fw7
   git pull
   dotnet build src/Clients/UniversalPOS.App -f net10.0-windows10.0.19041.0
   ```
   The app shows **0.26.0**. Nothing new is in the menu yet.
3. Allow the module for the store on the portal (*Stores and modules*), Sync now, then *Settings › What does this store sell?*: switch on
   **Computers and gadgets**. The menu shows *Computers & gadgets*.
4. *Setup* there: check the lenders and days, type your own deposit rule, Save.

### B. Products
5. Category *Power supplies* (*Settings › Categories, brands and units*): select it, 7 days replacement, 12 months, Save.
6. Product *650W PSU* in that category: serial number per unit, warranty blank. Product *Phone*: two IMEIs, 7 days, 12 months. A mouse: no serial numbers.

### C. Delivery
7. *Deliveries*: 650W PSU, scan `SN-A1`, `SN-A2`, `SN-A3`. The quantity becomes 3. Add the line. Scan two IMEIs for one phone (to type: `490154203237518` and
   `356938035643809`). Add 5 mice. Post.
8. Scan `SN-A1` in a new delivery: posting is refused.

### D. Sell
9. Type `SN-A1` in the scan box on Sell: the PSU is on the cart with its serial. Add a mouse. Choose *Sold by*. Pay cash.
10. The receipt shows `SN: SN-A1` and the warranty with its end date.
11. Put a PSU on the cart by name and tap Pay: it asks for the serial. Type `SN-X9`, which was never received. It sells, and shows under *Serial
    numbers › Only units to check*.
12. Open the sale of step 9 in *Sales*: serial, warranty and salesperson show.

### E. Claim and swap
13. In that sale tap **Warranty claim** on the PSU, type the problem, **Take in and print the slip**.
14. **Start checking**, then **Replace the unit** with `SN-A2`. As a cashier it asks for a manager's PIN. PSU stock is one less, no sale is made.
15. Look up `SN-A2`: its warranty ends on the first unit's date.
16. **Settle the bad unit** with the supplier: another unit comes back as `SN-B1`. The stock is one more.

### F. PC build
17. *New quotation*: a few parts by slot and the PC assembly fee, Save, Print. It says it is not a sale.
18. Change the price of one part in Products, then **Sell at the till**: the quoted price stays. Pay.
19. *Keep as a ready-made package*, and sell it once from the package list.

### G. Deposit
20. Receive 2 more PSUs, `SN-A4` and `SN-A5`. *New reservation* for one PSU with a ₱500 cash deposit. The slip has your deposit rule, and the X reading shows the ₱500 in the drawer.
21. Put all PSUs on a normal cart: it warns that one is reserved.
22. Pick up the reservation: ₱500 is already paid, the customer pays the rest.
23. Another reservation: give half back and cancel. It needs a manager.

### H. Installment
24. Sell the phone: ₱1,000 cash and the rest as **Installment**, with lender, months and approval code. *Installments* shows what the lender owes.
25. **The lender paid**: type the amount and the fee. The balance goes down. **Undo** puts it back.

### I. Repair, return and reports
26. *New repair* for something bought elsewhere: add a part and labor, **Ready for pick-up**, bill it at the till, hand it back.
27. Return the PSU of step 11 and choose its serial. The stock goes up and the unit is in stock again.
28. *Reports*: the Computers and gadgets reports match what you did. X reading and receipt numbers are as before.

### J. Second counter, second store, portal
29. Sync both counters of the store: the quotation, claim and deposit show on the other one. Finish one of them there.
30. Send a PSU with its serial to the other store. When it is received, the serial is in stock there.
31. Portal *Reports › Computers & gadgets*: what lenders owe, open claims, deposits. Find a serial in all stores.
32. Switch the module off: the menu item stays only while a claim or deposit is open.

Write down the number of each step that isn't right and what you saw.
