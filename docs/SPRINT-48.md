# Sprint 48: QR advance orders for the Store

Customers scan a branch's QR code with their own internet, see what that branch has, send an order, then pick it up and pay there. Drawings approved by the owner on
Jan 2, 2027 ("Yes, after the fixes"). App **0.49.0 (60)** and server, on top of docs/SPRINT-47.md and the security fixes of Jan 2. Change class: **minor** (an order is a
request; the sale at pick-up is a normal sale with the normal receipt, series and tax). SQLite migration `S48_StoreOrders`, PostgreSQL migration `S48_StoreOrders`, new
database rights (`db-roles.sql`). No new package.

## Rules

- **One link per poster** (`https://order.fourseventechnology.com/s/<22 random characters>`), made on the owner portal and switched off one by one. The last 5 characters are
  printed on the poster. It opens the poster's branch; *Change branch* lists the owner's other branches that take orders and are set to be shown.
- **A name is needed, a mobile number is optional.** Both are kept only on the counter that got the order and are erased within 24 hours after the order ends. They are never
  uploaded, and never put on the sale or the receipt. The server passes the order on and keeps only: which counter has which order link, and when it was sent.
- **Pick-up today**, within the order hours of the branch. The counter decides prices, hours and what is available; the page never shows how many are left.
- **Nothing is held until staff accept.** *Accept and hold* holds the items until 1 hour after the pick-up time (a setting). An order nobody answers is cancelled after 30
  minutes (a setting). At most 15 unanswered orders per branch (a setting).
- Staff can mark items as not available; the customer can send the order again without them.
- **Paid at pick-up** as a normal sale. The cart is priced again when it is opened, and the cashier is told when the total differs from what the customer saw.
- Each order has its own private link (`/o/<22 random characters>`). It shows the items, status and time, never a name or number. It stops after pick-up. Before *Accept* whoever
  has the link can cancel; after that only the phone that sent it.
- One counter per branch gets the orders. All counters of the branch show what is held ("38 PC · 2 held"), and the last-piece check counts it.

## Security

| Danger | What stops it |
|---|---|
| The order address leads to the portal or the API | `order.` answers only `/`, `/s/`, `/o/` and the page's own files: refused by tm-edge and again by the API. The other addresses refuse those paths |
| Guessing a link | 22 random characters (about 128 bits); the server keeps only a hash of an order link; no device, branch or business id in any link or answer |
| Programs that send orders | Cloudflare CAPTCHA checked by the API for every order. **Without its keys nobody can order** (the portal's sign-in does without them; ordering does not) |
| One person filling the list | Limits per network (an IPv6 /64 counts as one), per poster and per branch, 2 unanswered orders per phone, and the branch's own maximum |
| Ordering all stock away | Only *Accept* holds anything; every order ends by itself |
| A name that breaks the screen or a receipt | At most 40 characters; control and text-direction characters are taken out |
| Other sites using the page | Strict content policy, no framing, JSON only, same-site check, `__Host-` cookies |
| A switched-off branch | Never listed, never answered |

Also in this sprint, from the same security report: the API and the portal answer only to their own host names, and the portal's cookies have the `__Host-` prefix over HTTPS (everyone
signs in once more after the update).

## How it works

```
phone ──/s/…──▶ tm-edge (order.) ──▶ API: poster → branch → counter ──relay in memory──▶ counter (long poll, its own sign-in)
phone ──/o/…──▶                       API: hash of the link → counter ──relay──▶ counter answers with the status
```

| Part | Where |
|---|---|
| Settings per branch, posters, links, held items | `sync.order_branches`, `order_posters`, `order_links`, `order_holds`; `CloudStoreOrders` |
| Public pages and requests | `StoreOrderController`, `StoreOrders/www`, `OrderHosts` (host split), `OrderHumanCheck`, `StoreOrderLimits` |
| Calls to the counter | `PhoneRelay` (Sprint 19), its own instance. One API process only, as before |
| Counter: what a customer may do | `StoreOrderHandler` (no one signed in; items, check, send, status, cancel) |
| Counter: what staff do | `StoreOrderDesk`; the checkout marks the order as paid in the sale's transaction |
| Settings on the counters | Come with the stock download (`StockPullResponse.Orders` and `.Held`), within seconds of a change |
| Owner portal | *Store › QR orders*: branches, pop-up with the settings, posters |

## Owner portal

- *Store › QR orders* lists the branches. Opening one gives the pop-up: on/off, shown in *Change branch*, the counter, hours, how long items are held, when an unanswered order is
  cancelled, the most unanswered orders, and a phone or email for customers (one of the two is needed: RA 11967 and RA 10173 ask for a way to reach the store).
- *QR posters*: one line per poster with its ending, its orders of the last 30 days, a switch and *Print* (A4, `css/poster.css`; the whole link is never printed as text).
- Printing needs `Portal:OrderHost` and the Turnstile keys. Until then the page says that the address is not set up yet.

## Settings on the server

`ORDER_HOST` in `.env` (empty = no QR orders) goes to the API, the portal and tm-edge. The API and the portal answer only to `PUBLIC_HOST` (default `pos.fourseventechnology.com`), the LAN
address and localhost; the API also to `ORDER_HOST`. Any other name gets "400 Bad Request".

## Installing (the owner, or with the owner's yes per step)

Server first: an app older than 0.49.0 can't be chosen as the ordering counter, so nothing opens too early.

1. Backup, as for every update.
2. Cloudflare › Turnstile › the TindahanMate widget › add the host name `order.fourseventechnology.com`. The API refuses a check that was made on another name.
3. `ORDER_HOST=order.fourseventechnology.com` in `/srv/tindahanmate/.env`.
4. `install.sh` with the branch of this sprint: it runs the PostgreSQL migration and `db-roles.sql` by itself. Everyone signs in to the portal once more, with the code.
5. Cloudflare › Zero Trust › Networks › Tunnels › `tindahanmate` › Public hostname › add `order`, `fourseventechnology.com`, no path, HTTP, `tm-edge:8080`.
6. Check: `https://order.fourseventechnology.com/` shows "Order ahead, pick up at the store"; `/login` and `/api/health` on it say "Not found".
7. Publish app 0.49.0 and update the counter that will get the orders.
8. Portal › *Store › QR orders* › the branch: choose the counter, switch it on, save. *QR posters* › *Add a poster* › *Print*.

Way back: empty `ORDER_HOST`, run `install.sh` again. Selling doesn't need any of this.

## Owner's test

1. Scan the poster with mobile data (Wi-Fi off). The address must be `order.fourseventechnology.com`. Send a small order.
2. The counter shows a red number on the bag and a strip on *Sell*. Open it, *Accept and hold*. The phone says "Accepted" within seconds.
3. *Sell* shows "… held" on the item, also on another counter of the branch.
4. At the counter, open the order, take the payment. The receipt has no customer name. The phone's page says the order is finished.
5. Send another order and mark one item as not available: the phone offers to send it again without it.
6. Switch the poster off on the portal: scanning says that the QR code no longer works. Switch it on again.
7. Close the app on the counter: after a minute the page says that the branch takes no orders now.

## Tests

- `DeviceToCloudTests.StoreOrders`: one order from the poster to the payment with a real API, PostgreSQL and two counters; what a wrong price, a failed CAPTCHA, a stopped poster, a
  pause and another phone get; the host split; the limits; Cloudflare's answers.
- `PortalManagementPagesTests.QrOrders`: settings, posters, print page, and another business that tries the same addresses. `PortalSignUpTests`: cookies and host names.
- `SalesStoreOrderTests`: the counter's rules. The edge's rules were tried with a real Caddy.
- Not tried: the real Cloudflare, a real phone on mobile data, a real Z108.

## Open

- **BIR**: does a page that takes orders (no payment, no invoice) need its own registration? For the tax practitioner, with the same question for the kiosk.
- The privacy notice should be read by a lawyer.
- Cigarettes, vapes and alcohol show on the page like other items; staff check the age at pick-up. A switch per category can be added.
- Signing the Windows installer with our own key, so that the updater also checks who made it (from the security report), is separate work. Updates are still checked by SHA-256 over HTTPS.
