# Sprint 19: self-ordering kiosk and QR menu

Module: Fast food and café. Approved by the owner on Dec 26, 2026: **all three ways to order, kiosk first, payment at the counter**.
On Dec 26 the owner asked for more security and to go on building, so steps are tested together in the Beta app (docs/BETA.md).

| Step | What the customer uses | Needs internet | Status |
|---|---|---|---|
| 1 | A kiosk in the store, and the cashier's "Waiting to pay" list | No | Built, now with the security of §6. Owner test pending |
| 2 | A QR code in the café; the phone joins the store's Wi-Fi | No | Built, app 0.32.0 (37). Owner test pending, on real phones first (§7, 21 to 28) |
| 3 | A QR code that works with any internet, through the server | Yes, for the till and the phone | Built, app 0.33.0 (38) and server. Needs the server updated first. Owner test pending (§7, 29 to 33) |

## 1. Rules for all three

- **An order is a request until it is paid.** It has no receipt, no invoice number, no stock movement, and is in no total or report. It
  gets its own number (`Q12`), which is separate from the receipt series and from the order number the kitchen calls (`A27`).
- **The till decides the price.** The customer's device sends only what was picked. The till works out prices, sold-out items and
  availability again when the order arrives, and once more when it is paid. If the total is not the one the customer saw, the order is
  not taken and the customer sees the new menu.
- **The cashier takes the payment** as for any other order: change items, SC/PWD with the ID in hand, discounts, all ways of paying.
- **Unpaid orders leave the list after 15 minutes** (owner, Dec 26), or the time the store chooses (5 minutes to 2 hours). Closed ones are deleted after 30 days. They are working notes, never uploaded.
- **No table numbers.** The order has its number and, if the customer wants, a name.
- A repeated Send (double tap, bad Wi-Fi) gives the same number and never a second order.
- BIR: the kiosk prints and issues nothing. Questions for the tax practitioner are in the study (RMO 24-2023: registration and Permit to
  Use for ordering machines). Ask before using a kiosk in the live store.

## 2. How the devices talk

```
Kiosk device                                  Till (the cashier's device)
┌───────────────────────────────┐            ┌─────────────────────────────────┐
│ KioskPage: a web view         │            │ SelfOrderServer (port 5190,     │
│   http://127.0.0.1:…/<secret> │   store    │   Beta 5191): menu, photos,     │
│ KioskGateway: serves the page,│   Wi-Fi    │   price, order                  │
│   encrypts, passes on         ├═══════════▶│ SelfOrderHandler (Application)  │
│   menu, price and order       │            │ self_orders table               │
└───────────────────────────────┘            │ "Waiting to pay" on the till    │
                                             └─────────────────────────────────┘
```

- The server is a small one of our own on `TcpListener` (`Infrastructure/SelfOrdering/SmallHttpServer`). ASP.NET Core's server does not
  run on Android and `HttpListener` is not kept up. No new package.
- It listens only while self-ordering is on **and** the Fast food and café module is on. It answers only `/kiosk/…`.
- **Everything between kiosk and till is encrypted** (AES-256-GCM, `KioskSeal`). A kiosk is added once with a 12-character code from the till
  (10 minutes, one use). The code is never sent: both sides make a key from it (PBKDF2), and under that key the till gives the kiosk its own
  random 256-bit key. That key is never sent again; both keep it in their encrypted database. A kiosk can be removed on the till at any time.
- A message can't be read, changed, or sent a second time. The keys of a "round" come from the kiosk's key and a random number the till makes
  at every start and every 12 hours; in a round the till remembers every message it took. An answer belongs to one question only.
- An address that sends 10 requests in a minute that are not from a paired kiosk is **blocked for 10 minutes**. The cashier sees a notice, the
  set-up screen shows the address, and the audit trail gets an entry (at most one an hour). Making a new kiosk code lifts all blocks.
- Requests work while the till's screen is locked: no user is signed in for them. They run with the device's own store and can do
  three things only: read the menu, price a cart, add an order.
- Limits: 64 KB per request, 128 connections (32 per address), 10 seconds per request. Per order: 30 lines, 20 of an item, 60 items. Per kiosk:
  12 orders in 5 minutes and 20 unpaid orders at a time. All kiosks together: 60 unpaid orders.

**Phones (step 2).** The same server gives customers' phones the same page under `/m/<secret>/`. The secret is in the QR code. The till tells phones
apart by a random cookie. The poster can hold a second QR code that joins the customers' Wi-Fi. `OrderPoster` makes the A4 page and the slip.

**Over the internet (step 3).** The till asks the server "does any phone want something?" and waits up to 20 seconds for the answer
(`OnlinePhones`, `PhoneRelay`). The server passes a phone's request on and the till's answer back. So the store's router needs no change, the till
decides everything as in step 2, and the **server stores nothing**: no menu, no order, no database change. The address is
`https://pos.fourseventechnology.com/api/m/<till>/<secret>/`, which the server's proxy already sends to the API. The till needs a linked cloud
account. When the till has no internet or its app is closed, the page sends customers to the counter.

*Left out:* an order QR on the phone for when the store has no internet. The kiosk and the Wi-Fi menu already work offline.

## 3. Database (SQLite only, migration `S19_SelfOrders`)

`self_orders`: number of the day and code, where it came from, the request's own id (unique), order type, name, the cart as JSON, total,
status (Waiting, Paid, Removed, Expired), times, who closed it, and the sale it became. Nothing on the server changes.

The switch, the kiosk list and a kiosk's own set-up are rows in `app_settings` (`selforder.till`, `kiosk.setup`).

## 4. Screens

- **Fast food & café:** a button *Waiting to pay · 3* above the menu. It opens the list. *Open* puts the order in the cart; it stays
  on the list until it is paid, so clearing the cart loses nothing. *Remove* takes it off, *Remove all* clears the list, and *Pause
  self-ordering* sends customers to the counter for 30 minutes (or until the cashier starts it again). All three are in the audit trail.
- **Set up fast food > Self-ordering: kiosk and QR menu:** on/off, this till's address, *Add a kiosk* (shows the code), the time limit for unpaid orders, the paired kiosks. Below it: the menu on phones, its QR code, the customers' Wi-Fi, *Print* and *Save a poster*.
- **First screen of a new device > Use this device as a kiosk**, and the same on the self-ordering screen for a device that has a store.
- **Kiosk:** Dine-in or Take-out, menu, choices, order, name, number. It goes back to the start by itself. To leave, hold the store name at
  the top for 3 seconds and type the exit PIN.

## 5. Limits to know

- The kiosk and the till must be on the same network, and the till app must be open. The till's screen stays on while self-ordering is on.
- One till receives the orders. With two tills, choose one.
- The till's address must not change: reserve it in the router. If it changes, the kiosk's exit menu can enter the new one.
- Windows asks once to allow the app through the firewall, and needs an administrator to say yes (choose **Private networks**).
- Android can keep people in the kiosk (screen pinning). Windows only fills the screen: a keyboard can still leave it, so take it away.
- Phones must reach the till: the same network, or a guest Wi-Fi whose router lets guests reach the till's address (port 5190). Many guest
  networks block that. Then use the kiosk, or step 3. Don't put customers on a Wi-Fi with shared folders or cameras without a password.
- Android phones may use mobile data when the Wi-Fi has no internet, and then can't find the till. The poster says to turn mobile data off.
- Someone on the store's Wi-Fi can still disturb the connection itself (as with any Wi-Fi). The kiosk then sends customers to the counter.
  Keep customers on a separate guest Wi-Fi (docs/SECURITY.md §2).

## 6. When someone leaves, plays or attacks

| What happens | What the system does |
|---|---|
| A customer walks away without sending | After 90 seconds without a touch the kiosk asks "Are you still there?", 15 seconds later it clears the order and starts over. The till never saw it |
| A customer sends but does not pay | The order waits on the list and leaves it after the time limit (15 minutes unless changed). No sale, no stock, no kitchen ticket |
| Someone keeps sending fake orders | At most 12 in 5 minutes and 20 unpaid per kiosk, then the kiosk says to order at the counter. The cashier taps *Remove all* or *Pause self-ordering*. The kitchen makes nothing that is not paid |
| The same order is sent twice | One order, one number |
| A price is changed on the way or in the page | The till works out its own price; an order with another total is not taken |
| Someone listens on the Wi-Fi | They get only encrypted data: no menu, order, name, code or key |
| Someone sends recorded or changed messages | Refused, and counted as an attempt to break in |
| An unknown device tries the till | Refused. After 10 tries in a minute it is blocked for 10 minutes, and the cashier is told |
| Someone guesses the kiosk's exit PIN | After 5 wrong PINs a wait of 1 minute, then 5, 15 and 60 |
| Someone leaves the app on the kiosk | Android's app pinning keeps it in front. Turn on *Ask for PIN before unpinning* in Android's settings. No store is signed in on a kiosk |
| A kiosk is stolen | Remove it on the till. Its key stops working at once. It holds no sales or customers unless the device has a store of its own |

**Customers' own phones (step 2).** A phone can't get an encrypted page from a till, because it trusts no certificate a till could have. So a
phone gets only what is on the menu board, and may only send an unpaid order:

| What happens | What the system does |
|---|---|
| Someone listens on the customers' Wi-Fi | They can see the menu and phone orders with the optional name. No payment data, no records of the store. Kiosk traffic stays encrypted |
| One phone sends order after order | One unpaid order per phone. One address: 12 orders in 5 minutes. All phones: 40 in 5 minutes and 30 unpaid, so the kiosk always has room |
| Someone shares the link or keeps a photo of the QR code | It works only on the store's network. *Make a new QR code* stops every old one at once |
| Someone changes the page on their phone | The till checks items, choices and total itself, as for the kiosk |
| Many phones at once | At most 4 of their requests are worked on at a time, so the cashier's screen stays quick |

**Phones over the internet (step 3)** have the same rules, and these:

| What happens | What the system does |
|---|---|
| Someone listens on the way | HTTPS: they see nothing |
| Someone far away sends fake orders | At most 15 unpaid orders from the internet, one per phone, 12 in 5 minutes per address. People in the store always have room. *Pause* stops them, *Make a new QR code* shuts them out within 20 seconds |
| Someone floods the server | 600 requests a minute per address, 64 waiting per till; the till hears the menu question once in 10 seconds |
| Someone tries to reach the store's or another client's data | These addresses never open the database and pass only four requests: menu, photo, price, order. A till answers only for itself |
| A hacked till sends a harmful page | The server gives out its own page only; what a till sends is always data or a picture |

## 7. Test checklist (Beta)

You need two devices on the same Wi-Fi: the till (for example the PC) and a kiosk (a tablet, phone or the Z108). Install the Beta app on both.

**Set up**
1. Till: open the Beta app with the sample store. Go to *Fast food & café > Set up > Self-ordering* and switch it on. On Windows, allow
   it through the firewall (Private networks).
2. Till: tap *Add a kiosk*. A code like `ABCD-2345-WXYZ` and the till's address show.
3. Kiosk: on the first screen tap *Use this device as a kiosk*. Type the address and the code, a name, and an exit PIN. Tap *Start the kiosk*.

**Order and pay**
4. Kiosk: tap Dine-in, add an item with a size and a meal, change the quantity, type a name, tap *Send order*. A large number shows (Q1).
5. Till: *Waiting to pay · 1* shows by itself. Open it, tap *Open* on Q1. The items, prices and name are the ones from the kiosk.
6. Pay in cash. The order number (A…), kitchen ticket and receipt come as always. Q1 is off the list.
7. Send another order, open it, add SC/PWD and an extra item, then pay.
8. Send another, open it, clear the cart. It is still on the list. Tap *Remove*. It is gone.

**When things go wrong**
9. Till: mark an item sold out. Kiosk: it shows Sold out within half a minute and can't be ordered.
10. Till: lock the screen. Kiosk: an order still goes through and is on the list after you unlock.
11. Kiosk: turn its Wi-Fi off and tap Send. It says the order was not sent. Turn Wi-Fi on and tap again: one order arrives, not two.
12. Kiosk: leave an order half done for a minute and a half. It asks, then goes back to the start.
13. Kiosk: restart the device and open the app. It goes straight to the kiosk.
14. Kiosk: hold the store name for 3 seconds. A wrong PIN is refused, the right one opens the exit menu.
15. Till: remove the kiosk under *Self-ordering*. The kiosk says to order at the counter.

**Security**
16. Till: add the kiosk again, with a wrong code first. The wrong code is refused, the right one works.
17. Till: under *Waiting to pay* tap *Pause self-ordering*. The kiosk says to order at the counter within half a minute. Start it again.
18. Kiosk: send many orders quickly. After 12 it says many orders are waiting. Till: tap *Remove all*. The list is empty.
19. Till: set *Unpaid orders go away after* to 5 minutes. Send an order and wait. It leaves the list by itself. Set it back to 15.
20. Kiosk: type a wrong exit PIN five times. It asks to wait a minute, and five minutes after five more.

**QR menu on phones (step 2)**
21. Till: under *Self-ordering* switch on *Customers can order on their own phone*. Fill in the customers' Wi-Fi and save. Print the QR code.
22. Android phone, on the store's Wi-Fi: scan the menu code. The menu opens. Order, and see the number. The till shows it as *Phone*.
23. The same with an iPhone.
24. Android phone with mobile data on and a Wi-Fi **without internet**: does the menu open? If not, turn mobile data off and try again. Tell us
    which phones needed that.
25. Phone: scan the Wi-Fi code first on a phone that never joined. It joins without typing the password.
26. Phone: lock it, open the page again. The number is still there. Order again before paying: it says the first order is not paid.
27. Till: tap *Make a new QR code*. The old code shows "Please order at the counter". Print the new one.
28. *Save a poster*, open the file in a browser and print it on A4. Both codes scan from about a metre away.

**QR menu over the internet (step 3).** First update the Beta server from the same commit (docs/BETA.md) and link the till to it.
29. Till: under the QR menu switch on *Work over the internet*. No orange text shows after a few seconds. Print the new code.
30. Phone on **mobile data**, not on the store's Wi-Fi: scan, order, see the number. The till shows it as *Phone, internet*.
31. Till: unplug its internet. The phone says the menu is not available within half a minute. The kiosk still works.
32. Till: *Pause self-ordering*. The phone says to order at the counter.
33. Till: *Make a new QR code*. The old code stops within 20 seconds.
