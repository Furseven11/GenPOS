# Sprint 13 — Stock transfers between stores

Status: **APPROVED by the owner Dec 23** with the suggested answers, then "build now". **BUILT Dec 23**, app 0.25.0 (27), on its own branch on
top of 0.24.0. The owner's test is §4. The approved plan is the Claude Doc linked in the project.

## 1. Rules

- Between stores of one business account. With one store the screens are hidden. Stock items only, in any pack size.
- The goods leave the sender's stock when sent and enter the receiver's when counted. In between they are in neither store.
- You can't send more than is on hand. Goods leave at the sender's average cost; the receiver's average is worked out again.
- Owner, admin and manager send, cancel and settle (`inventory.transfer`); a cashier needs a manager's PIN. Receiving uses `inventory.receive`.
  Costs only show to those who may see costs. The slip shows quantities only.
- Receiving: scan or type what arrived, or *All arrived*. If something is short, choose *the rest is coming* (stays open) or *that is all*.
  More than was sent is refused.
- What is missing is settled at the sending store: put back (only on the device that sent it) or loss.
- Cancel until the other store received it. Once uploaded that needs internet, because the server decides. After that, return goods with a new transfer.
- Received twice, or received after a cancel, can't be prevented between offline devices. It is flagged on the devices and the portal, and a
  manager takes one receipt back on the device that recorded it.
- Selling is never blocked. Starting a stock count warns when a transfer to this store is not received yet.

## 2. How it is built

- `StockTransfer` + append-only entries (Domain). Status, totals and problems are worked out from the entries, so every device, the server and
  the portal reach the same result in any order.
- Each device changes only its own stock. `StockTransferHandler` writes transfer, movements, balance, outbox event and audit in one transaction.
- The server files the events in `sync.transfer_events` and checks who may record what. `GET /api/sync/pull/transfers` gives a store only its
  own transfers (cursor `sync.transfer_cursor`); `POST /api/sync/transfers/{id}/cancel` grants or refuses a cancel under a lock.
- A device needs a cloud link to send. Drafts stay on the device.
- **Fixed on the way**: a store added in the app is now a store on the server too, so an activation code can be made for it.

## 3. Limits in this version

- No stock requests from a store, no transfers made on the portal (added in docs/SPRINT-37.md), no QR on the slip, no expiry or lot numbers.
- Transfers don't make supplier cost lots; the average cost is kept.
- An item must be on the receiving device before it is received (it arrives with a normal sync).
- The screens compile for the app but have not been run on Windows or the Z108 yet: that is what §4 is for.

## 4. Test checklist (once)

You need the server and **two devices**, for example the PC and the Z108. Use test data, and take a backup first.

### A. Update
1. Update the **server first**, as in `SPRINT-11.md` §8 Step 1, with `BRANCH=claude/project-thread-rkheya`.
2. On the PC:
   ```powershell
   git fetch origin
   git checkout claude/project-thread-rkheya
   git pull
   dotnet build src/Clients/UniversalPOS.App -f net10.0-windows10.0.19041.0
   ```
   The app shows **0.25.0**. With one store there is no *Transfers between stores* button in Settings.

### B. Second store
3. *Settings › Business and stores*: add a store with code `B2`. *Settings › Sync › Sync now*. The portal now lists it, and *Transfers between
   stores* shows in Settings and under *Deliveries, adjustments and counts*.
4. On the server, make a code for its device (replace `YOURCODE` with your business code):
   ```bash
   sudo machinectl shell fursevenpos@ /bin/bash -lc '/srv/tindahanmate/app/deployment/cloud/scripts/tm-admin.sh activation-code create --kind join-branch --tenant YOURCODE --branch B2 --hours 24'
   ```
5. Install 0.25.0 on the second device, choose *Link to account* and enter the code. Make its first user, then Sync now: your products are there.

### C. Send and receive
6. PC: receive 100 KG of a rice item that also has a sack of 25 KG. *Transfers › New transfer*, to B2, 2 SACK, **Save draft**. Stock is still 100 KG.
7. Open the draft, **Send**. Stock is 50 KG. The slip prints with a TRF number, *NOT A SALE*, and no prices.
8. Try to send 5 SACK more: it is refused.
9. Sync now on the PC, then on B2. Home on B2 says **On the way to you**. Its rice stock has not changed yet.
10. B2: open it, tap **All arrived**, **Receive**. Stock is 50 KG. Sync both: the PC shows *Received*.

### D. Something missing
11. Send 1 SACK, sync both. On B2 type `0.8`, Receive, choose *The rest is coming*: it stays open.
12. Receive again with `0.1` and choose *That is all*. Sync both. The PC shows *Goods are missing: settle it*, 2.5 KG.
13. PC: type half of it and **Put back into stock**, then the other half **Record as a loss**. The transfer is finished and the stock is right.

### E. Cancel
14. Send 1 SACK, don't sync, **Cancel this transfer**: the stock is back.
15. Send 1 SACK, sync both, receive it on B2 and sync B2. Cancel on the PC: it is refused with the reason.
16. Send 1 SACK, sync the PC, switch off its internet, cancel: it says internet is needed. Switch it on and cancel: it works.

### F. Who may do what
17. Sign in as a cashier: sending asks for a manager's PIN, and no costs show.
18. With a transfer on the way to B2, start a stock count on B2: it warns first.

### G. Portal
19. *Reports › Transfers*: every transfer with its status, the value on the way and what was lost. A transfer nobody received for 3 days shows on the dashboard.
20. A normal sale, X reading and receipt numbers are as before on both devices.

Write down the number of each step that isn't right and what you saw.
