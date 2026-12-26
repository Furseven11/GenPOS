# Sprint 19: self-ordering kiosk and QR menu

Module: Fast food and café. Approved by the owner on Dec 26, 2026: **all three ways to order, kiosk first, payment at the counter**.
Each step is tested in the Beta app before the next one starts (docs/BETA.md).

| Step | What the customer uses | Needs internet | Status |
|---|---|---|---|
| 1 | A kiosk in the store, and the cashier's "Waiting to pay" list | No | Built, app 0.31.0 (36). Owner test pending |
| 2 | A QR code in the café; the phone joins the store's Wi-Fi | No | Not started. Starts with a test on real phones |
| 3 | A QR code that works from anywhere, through the server | Yes, with an order QR for when the store is offline | Not started |

## 1. Rules for all three

- **An order is a request until it is paid.** It has no receipt, no invoice number, no stock movement, and is in no total or report. It
  gets its own number (`Q12`), which is separate from the receipt series and from the order number the kitchen calls (`A27`).
- **The till decides the price.** The customer's device sends only what was picked. The till works out prices, sold-out items and
  availability again when the order arrives, and once more when it is paid. If the total is not the one the customer saw, the order is
  not taken and the customer sees the new menu.
- **The cashier takes the payment** as for any other order: change items, SC/PWD with the ID in hand, discounts, all ways of paying.
- **Unpaid orders leave the list after 30 minutes.** Closed ones are deleted after 30 days. They are working notes, never uploaded.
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
│   adds the key, passes on     ├───────────▶│ SelfOrderHandler (Application)  │
│   menu, price and order       │            │ self_orders table               │
└───────────────────────────────┘            │ "Waiting to pay" on the till    │
                                             └─────────────────────────────────┘
```

- The server is a small one of our own on `TcpListener` (`Infrastructure/SelfOrdering/SmallHttpServer`). ASP.NET Core's server does not
  run on Android and `HttpListener` is not kept up. No new package.
- It listens only while self-ordering is on **and** the Fast food and café module is on. It answers only `/kiosk/…`.
- A kiosk is paired once with a 6-digit code from the till (10 minutes, one use, 5 wrong tries). It then has its own key; the till keeps
  only the key's SHA-256. A kiosk can be removed on the till at any time.
- Requests work while the till's screen is locked: no user is signed in for them. They run with the device's own store and can do
  three things only: read the menu, price a cart, add an order.
- Limits: 64 KB per request, 64 connections, 10 seconds per request, 30 lines and 20 of an item per order, 60 waiting orders.

## 3. Database (SQLite only, migration `S19_SelfOrders`)

`self_orders`: number of the day and code, where it came from, the request's own id (unique), order type, name, the cart as JSON, total,
status (Waiting, Paid, Removed, Expired), times, who closed it, and the sale it became. Nothing on the server changes.

The switch, the kiosk list and a kiosk's own set-up are rows in `app_settings` (`selforder.till`, `kiosk.setup`).

## 4. Screens

- **Fast food & café:** a button *Waiting to pay · 3* above the menu. It opens the list. *Open* puts the order in the cart; it stays
  on the list until it is paid, so clearing the cart loses nothing. *Remove* takes it off.
- **Set up fast food > Self-ordering kiosk:** on/off, this till's address, *Add a kiosk* (shows the code), the paired kiosks.
- **First screen of a new device > Use this device as a kiosk**, and the same on the self-ordering screen for a device that has a store.
- **Kiosk:** Dine-in or Take-out, menu, choices, order, name, number. It goes back to the start by itself. To leave, hold the store name at
  the top for 3 seconds and type the exit PIN.

## 5. Limits to know

- The kiosk and the till must be on the same network, and the till app must be open. The till's screen stays on while self-ordering is on.
- One till receives the orders. With two tills, choose one.
- The till's address must not change: reserve it in the router. If it changes, the kiosk's exit menu can enter the new one.
- Windows asks once to allow the app through the firewall, and needs an administrator to say yes (choose **Private networks**).
- Android can keep people in the kiosk (screen pinning). Windows only fills the screen: a keyboard can still leave it, so take it away.
- The store's Wi-Fi carries the menu and the orders without encryption. They hold no payment data; the name is optional. Keep customers on a
  separate guest Wi-Fi (docs/SECURITY.md §2).

## 6. Test checklist (Beta)

You need two devices on the same Wi-Fi: the till (for example the PC) and a kiosk (a tablet, phone or the Z108). Install the Beta app on both.

**Set up**
1. Till: open the Beta app with the sample store. Go to *Fast food & café > Set up > Self-ordering kiosk* and switch it on. On Windows, allow
   it through the firewall (Private networks).
2. Till: tap *Add a kiosk*. A 6-digit code and the till's address show.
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
15. Till: remove the kiosk under *Self-ordering kiosk*. The kiosk says to order at the counter.
