# Sprint 21: last-piece check

Step 2 of "many tills, one store" (step 1: docs/SPRINT-20.md). Approved by the owner on Dec 28, 2026, for Beta. App 0.35.0 (45) and server.
Status: built and tested on the development machine; owner's Beta test (§5) pending. Not run on a Z108 or a Windows PC yet.

Question it answers: two tills punch the same item at almost the same time, and only one is left.

## 1. Rules

- A setting for each store, off until the store turns it on. It is for all tills of the store.
- An item is checked only when the sale would leave fewer than the chosen number (default 5, in the item's smallest unit). Everything else is sold
  as before, without waiting. Items without a stock record in the store are never checked.
- The till that asks first holds the pieces. The other till sees which till has them.
- Paying always asks once more, so the answer counts at the moment of the sale.
- A hold ends when the item is removed, the cart is cleared or parked, the sale is paid, or after 5 minutes without a change.
- Selling anyway is possible, because the shelf can be right and the system wrong: it asks for a yes and needs the right `sales.last_piece`
  (managers; a cashier asks for a manager's PIN). The audit log of the sale keeps the items.
- Without internet the till warns and sells (default), or asks for a manager if the store chose that. It never blocks a store from selling.

## 2. How it works

```
Till A: punches the item ──holds 1──▶ server: 1 left, 0 held   ▶ "yours"
Till B: punches the item ──holds 1──▶ server: 1 left, 1 held by A ▶ "The last piece is being sold on Till A."
Till A: pays, sale saved ──sold 1───▶ server counts it as gone until the sale itself arrives
```

| Part | Where |
|---|---|
| Deciding, one question at a time per business | `CloudStockHolds`: same lock as the filing of stock changes, so stock and holds are one picture |
| Endpoints | `SyncController`: `PUT holds`, `PUT last-piece`. Business and store come from the device's sign-in, never from the request |
| Tables | `sync.stock_holds`, `sync.stock_rules` (migration `S21_LastPiece`). Holds are not stock: the ledger is not touched |
| On the till | `LastPieceCheck` (cart and payment), `LastPieceDesk` (newest cart counts, sold pieces stay on the list until filed) |
| Who decides | `ILastPieceDecider`. Now the cloud; step 4 can put a till on the store's Wi-Fi in its place |
| Screens | Red line on the item (Sell and fast tills), question at payment, *Settings › Last-piece check* |

- **Waiting:** while punching, nobody waits; the message comes when the answer comes. At payment the longest wait is 3 seconds, and only for almost-out items.
  After a question without an answer the till counts as offline for 10 seconds, so the next customers don't wait again.

## 3. Limits

- The check is as right as the stock numbers. Turn it on after a count; wrong numbers mean extra manager approvals.
- Two offline tills can still both sell the last piece. That ends only with store Wi-Fi sync (step 4).
- Open orders and self-orders are checked like any cart. E-wallet and bills transactions are not: they sell no stock.
- Changing the setting needs internet. Other tills get it within seconds while online.

## 4. Update order

Server first, then app 0.35.0 on every till of the store. An older app goes on without the check, so leave the setting off until all tills have it.

## 5. Owner's Beta test, two devices

Preparation: Beta server on this branch; Beta app 0.35.0 on both devices, linked to the same Beta store; *Sync* says "Nothing waiting" on both.
Choose an item and set its stock to 1 with a count.

| # | Do | Expected |
|---|---|---|
| 1 | Setting still off: punch the item on both | No message on either device |
| 2 | *Settings › Last-piece check*: on, 5, *Warn and sell*, Save | "Last-piece check is on for this store." The other device shows it on after a few seconds |
| 3 | Device 1: punch the item. Device 2: punch the same item | Device 2 shows "The last piece is being sold on ..." with the name of device 1 |
| 4 | Device 1: remove the item. Device 2: remove it and punch it again | No message on device 2 |
| 5 | Device 2 keeps it. Device 1 (as cashier): punch it and press Pay | "Is it on the shelf?" *Go back* returns to the sale; nothing is sold |
| 6 | The same, but *Sell anyway* | Asks for a manager's PIN. Cancel it |
| 7 | Device 2: pay | The sale is saved. Device 1 punches the item again and sees "None left in the store's stock." |
| 8 | Set the stock to 1 again. Punch it on both and press Pay at the same time | One sale goes through; the other device asks "Is it on the shelf?" |
| 9 | Set the stock to 1. Wi-Fi off on device 1, punch and pay there | A warning that the till is offline, and the sale goes through |
| 10 | Sell an item with plenty of stock, several times | As fast as before, no message |

## 6. Tests in the repository

`DeviceToCloudTests.LastPiece` (two tills against the real API and PostgreSQL: first punch wins, paying at the same moment, sold pieces counted once,
forgotten cart, offline, other business and blocked device), `SalesLastPieceTests` (cashier needs a yes and a manager), `UpgradeTests`.
