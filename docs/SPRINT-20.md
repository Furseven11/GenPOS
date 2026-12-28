# Sprint 20: many tills, one store, one set of numbers

Plan: "many tills, one store" (six steps). The owner approved **step 1 only** on Dec 28, 2026, for Beta. Steps 2 to 6 (last-piece check, utang and
supplier balances, store Wi-Fi sync, portal stock and prices, device control) are not approved.

Step 1: shared stock, quantity prices and low-stock levels. App 0.34.0 (44) and server. Status: built and tested on the development machine;
owner's Beta test (§5) pending. Not run on a Z108 or a Windows PC yet.

## 1. Rules

- Every till keeps its own complete copy, so selling never waits for the internet or for another till.
- A stock change is recorded once, by the till that made it, and never edited. Tills exchange changes, not totals.
- Each change has an id. Receiving it twice, or in another order, gives the same stock.
- The server numbers the changes and works out the store's average cost; tills take over that cost. Clocks of devices decide nothing.
- A till uploads only its own changes. A device gets only the store its sign-in belongs to.

## 2. How it works

```
Till A: sale saved ──upload at once──▶ server files it, gives the next number, adds up the store's stock
Till B: waiting question (20 s) ◀──"stock changed"── server
Till B: asks for changes after its last number, adds the new ones to its own ledger
```

| Part | Where |
|---|---|
| Numbers, balance, cost rule | `reporting.file_stock_movement`, `apply_stock_balance`, `file_stock_level` (migration `S20_SharedStock`) |
| Download and "something changed" | `SyncController` (`pull/stock`, `pull/stock/totals`, `tills`, `changes`), `CloudStockLog`, `StoreChangeSignal` |
| Applying on the till | `SharedStockRunner`, `SharedStockApplier`, `StockBalance.ApplyRemote`. The applier does not know the cloud, for step 4 |
| Upload after each save, waiting question | `LiveSync`, `OutboxSignal`. The full sync every 2 minutes stays as the safety net |
| Sales first | `WriteGate`: one queue for saving; people at the till go before downloads, which are saved 50 records at a time |
| Screens | *Stock updated …* on Stock and Sync, "other till" in the item history, a warning before a count (`StockFreshnessHandler`) |

- **Once a day**, when nothing waits in either direction, the till compares its stock with the server's. If they differ it downloads the list again and
  reports the problem.
- **A change that comes before its product** waits in `sync_inbox` and is added when the product arrives.
- **Portal price changes** come from another program than the API, so they still arrive with the 2-minute sync.

## 3. What does not change

- Two offline tills, or two that sell in the same second, can both sell the last piece. The stock shows -1 (step 2).
- Utang and supplier balances are still per till (step 3). Do not receive a delivery twice.
- A posted stock document can be opened and reversed only on the till that made it.

## 4. Update order

1. Server first. Installed apps go on as before. The update fills in the older stock changes; allow a few minutes with a long history.
2. Then app 0.34.0 on **every** till of the store, on the same day. Let each till upload first (*Sync* says "Nothing waiting").
3. Do not correct stock on the tills to make them equal beforehand. They come together by themselves. Afterwards, count what looks wrong, once, on one till.

An older till uploads its sales, so the others see them, but it does not see theirs until it is updated.
If something goes wrong: stock changes are never deleted, and the app makes a copy of its database before the update.

## 5. Owner's Beta test, two devices

Preparation: Beta server on this branch; Beta app 0.34.0 on the PC and on the Z108 (or a phone); both linked to the **same** Beta store
(docs/BETA.md §3). Open *Sync* on both and wait for "Nothing waiting".

| # | Do | Expected |
|---|---|---|
| 1 | Open the same item under *Stock* on both | The same number, and "Stock updated" with the time |
| 2 | PC: receive 10 of it | The other device shows 10 more within about 10 seconds |
| 3 | Other device: sell 3 | The PC shows 3 fewer. The item history on the PC says "other till" |
| 4 | Void that sale | The 3 are back on both |
| 5 | Switch off Wi-Fi on the Z108. Sell 2 there and 4 on the PC | Both go on selling; each shows only its own sales |
| 6 | Wi-Fi on again | Both show 6 fewer within about a minute, without touching anything |
| 7 | PC: set a quantity price and a low-stock level | Both are on the other device; its Sell screen uses the quantity price |
| 8 | Switch the Z108's Wi-Fi off, wait 6 minutes, start a stock count on the PC | A warning names the Z108. Choose "Not yet" |
| 9 | Wi-Fi on, wait for "Stock updated", count one item on the PC and post | Both show the counted number |
| 10 | Portal, *Reports › Stock* | The same numbers as both devices |
| 11 | Sell quickly, 10 sales one after the other, while the other device also sells | Paying feels as fast as before |

## 6. Tests in the repository

`DeviceToCloudTests.SharedStock` (two and three tills against the real API and PostgreSQL, random order, offline and back, blocked and foreign
devices, live update), `SharedStockPersistenceTests` (once only, waiting changes, sales during a long download), `WriteGateTests`, `UpgradeTests`
(older records, same cost rule on server and device).
