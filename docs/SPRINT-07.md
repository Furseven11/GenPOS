# Sprint 07 — Cash and day close: shifts, cash in/out, X- and Z-readings

Goal: the cashier **opens a shift with a starting cash fund, every peso in and out of the drawer is recorded, the
shift is closed with a cash count**, and the terminal ends each business day with a **Z-reading** that BIR expects
(`docs/COMPLIANCE-PH.md` §2). The X-reading is the cashier's accountability slip for a shift. All totals already
exist from Sprint 06 (terminal totals, series numbers, e-journal); this sprint adds the drawer, the counts and the
reading documents.

This is roadmap **Phase 4c** (`docs/ARCHITECTURE.md` §8, row 8). It builds on Sprint 05 (cash sales, change),
Sprint 05b (utang collections in cash) and Sprint 06 (returns, totals, e-journal).

**Not in this sprint:** expenses as a full module with categories and reports (Sprint 08; a cash-out here can be
marked "expense" with a note, and Sprint 08 picks those up), on-device sales/profit reports and the owner dashboard
(Sprint 08), backup/restore (Sprint 09), monthly eSales export (with the backend reports, Sprint 08), sync of these
records (server phase).

## Status

**Approved Dec 13, 2026 with all defaults** (shift required, shared drawer per terminal, blind count, manager for
every cash out, manager Z once per business day after all shifts close and none on zero-sales days, ₱100 over/short
threshold). **Built Dec 13** (app 0.8.0, migration `S7_CashSessions`, permissions catalogue 7). **PC check PASSED Dec 13** (owner: "Tested, proceed next"). Waiting for
the Z108 checks (task 8). Standing rule: no paid tools or subscriptions.

## Design summary

| Area | Design |
|---|---|
| Shift (cash session) | Per terminal (one cash drawer), **one open shift at a time**. Open = who, when, **starting cash fund** (e.g. ₱1,000 change fund). While no shift is open, the till shows "Open shift" instead of selling (question 1). Every cash sale, change given, utang payment in cash, cash refund, payment void, cash in and cash out is tied to the open shift, so the drawer's **expected cash** is always known. Several cashiers can sell in the same shift (shared drawer, question 2); the X-reading shows the totals per cashier. |
| Cash in / cash out | Reason types: **change fund added**, **pickup to safe** (owner takes cash out mid-day), **expense paid from drawer** (with a note; Sprint 08 lists them as expenses), **other**. Cash in needs no approval; **cash out needs a manager** (question 4). Each one prints a small slip and goes into the e-journal. |
| No-sale drawer open | "Open drawer" button with a reason and **manager approval**; recorded and audited (count shown on the X- and Z-readings). This is not a "no-sale mode": no sale is created or hidden. |
| Close shift (cash count) | The cashier counts the drawer by **denomination** (₱1000, 500, 200, 100, 50, 20 bills; ₱20, 10, 5, 1, 0.25 coins — configurable) or types one total. Non-cash methods (GCash, Maya, card, bank) show their recorded totals to compare against the app/terminal. **Blind count** by default: the cashier enters the count first, then sees expected vs counted and the over/short (question 3). Any over/short asks for a reason; over the threshold (default ₱100) needs a manager (question 6). Prints the **X-reading**. |
| X-reading | Per shift: terminal, shift no., cashier(s), opened/closed times, starting fund, sales count and first/last series numbers, gross, discounts (regular, SC/PWD, BNPC), VAT breakdown, voids, returns, net, **sales by payment method**, utang collections, cash in/out list, no-sale opens, expected cash, counted cash, over/short. **Can be printed any number of times** (reprints marked `REPRINT`), also mid-shift as a "shift so far" X-reading without closing. Stored and journaled. |
| Z-reading (end of day) | Per terminal, **once per business day**, after all shifts are closed, by a **manager** (question 5). Contents per COMPLIANCE-PH §2: **Z-counter** (increments by one, never resets), reset counter (always 0), business date, beginning and ending series numbers (sales, voids, returns), **previous and present accumulated grand total**, gross sales, discounts by type, VATable sales, VAT, VAT-exempt and zero-rated sales, VAT exemptions, voids, returns/refunds, net sales, payment-method breakdown, cash in/out, over/short, counts. Taken from the terminal totals ledger **since the previous Z**, so it always reconciles with the e-journal and the grand total (proven by tests). Immutable, journaled, reprintable with `REPRINT`. |
| Missed Z | If a previous business day has sales but no Z-reading, the app reminds the manager at sign-in and before the first sale of the new day, and the next Z covers everything since the last one (dated with the earliest business day it covers, with the period printed). Zero-sales days: no Z by default (question 5; ask the tax practitioner). |
| Readings history | Readings screen: list of X- and Z-readings by date, view text, reprint, export TXT/CSV (from the e-journal). |
| Permissions | New (catalogue version 7): `cash.shift` (open/close own shift; Cashier), `cash.in` (Cashier), `cash.out` (approvable; Manager), `cash.no_sale` (approvable; Manager), `cash.close_other` (close a shift another cashier left open; Manager), `readings.x` (Cashier, own shift), `readings.z` (approvable; Manager), `cash.variance_over_limit` (approvable; Manager). Upgraded installs get them once. |
| Settings | `business_settings` key `cash`: shift required to sell, shared drawer, blind count, denominations, variance threshold, default starting fund. |
| Speed | Closing a shift with 500 sales and taking a Z-reading for a 1,000-sale day each under 1 s. |

### Database changes (SQLite migration `S7_CashSessions`, additive)

`cash_sessions` (terminal, shift number per terminal, opened_by, opened_at, starting fund, closed_by, closed_at,
expected cash, counted cash, over/short, reason, approved_by, status Open/Closed, x_reading_id) ·
`cash_movements` (session, type CashIn / CashOut / NoSale, reason type, amount, note, user, approved_by, slip
number) · `cash_count_lines` (session, denomination, quantity, amount) · `cash_session_tenders` (session, payment
method, expected, counted — for non-cash comparison) · `readings` (terminal, type X/Z, number, z_counter, business
date(s), period from/to, all totals as columns, text, created_by, approved_by) · `sales.cash_session_id`,
`customer_payments.cash_session_id`, `customer_payment_voids.cash_session_id`, `sale_returns.cash_session_id`,
`sale_voids.cash_session_id` · `document_series` gets types **ZReading** (the Z-counter) and **CashSlip** ·
`terminal_total_balances` gains `last_z_entry_id` (where the next Z starts).

Existing sales from before the upgrade have no shift; the first Z-reading after the upgrade covers everything since
the terminal's first sale (the previous grand total is ₱0).

### Affected projects

Domain (cash session and its expected-cash math, movements, counts, readings, Z-counter), Application (shift
handler, cash in/out/no-sale, close with count and variance approval, X/Z builders from terminal totals, reading
documents, missed-Z check, checkout/returns/payments tied to the open shift), Infrastructure.Sqlite
(configurations, migration, queries), App (shift bar on the till, Open shift, Cash in/out, Open drawer, Close shift
with denomination count, X-reading, Z-reading, readings history, cash settings), tests. **No new NuGet packages.**

## Tasks

- [x] 1. **Domain.** Cash session (open, record movements, expected cash = fund + cash sales − change − cash
        refunds + cash collections − payment-void refunds + cash in − cash out), count lines, over/short, close;
        X/Z reading models; Z-counter. Unit tests, including the drawer math with split payments and refunds.
- [x] 2. **Application.** Open/close shift; cash in, cash out, no-sale with approvals; sales, returns, voids and utang
        payments take the open shift in the same unit of work (and are refused when a shift is required and none is
        open); X-reading (also mid-shift); Z-reading from the terminal totals since the last Z, with all shifts
        closed; missed-Z check; reprints marked `REPRINT`; everything journaled and audited. Permissions v7 and the
        one-time upgrade.
- [x] 3. **Documents.** Cash in/out slip, no-sale slip, X-reading and Z-reading layouts (32/48 columns), never
        titled as a sales document; compliance tests.
- [x] 4. **Infrastructure.Sqlite.** Configurations, migration `S7_CashSessions`; upgrade test from S6 (old sales
        without a shift, first Z covers them); Z reconciles with the e-journal and the grand total; rollback test (a
        failed close or Z writes nothing and uses no number); speed tests.
- [x] 5. **App screens:** shift bar on the till (shift no., cashier, Cash in, Cash out, Open drawer, Close shift),
        Open shift, Close shift with denomination count and blind count, X-reading, Z-reading (manager), Readings
        history, Cash settings, Home buttons.
- [x] 6. **Tests and build.** Unit and integration tests; view models compile-checked; CI green.
- [x] 7. **Run on the owner's PC.** (passed Dec 13) Open a shift with ₱1,000; sell cash, GCash and on account; take an utang payment;
        do a cash return; cash out a pickup (manager); open the drawer (manager); close with a count ₱20 short (reason);
        X-reading; Z-reading; next day the Z-counter is 2 and the previous grand total matches.
- [ ] 8. **Z108 (next branch visit).** Shift bar and count screen on the portrait screen; cash drawer kick on RJ12 if
        a drawer is attached; X/Z print on the built-in printer.
- [x] 9. Docs: `DATABASE.md` S7 marks, `CHANGELOG.md` 0.8.0 (minor), `COMPLIANCE-PH.md` status, files changed.

## As built

- **Domain** (`Domain/Cash`): `CashSession` (per terminal, number from the `Shift` series, starting fund, owned count
  lines, `Close` records expected, counted, over/short, reason, closer and approver; `MarkInZ`), `CashMovement`
  (append-only, signed amount, kinds Sale / SaleVoid / Return / Payment / PaymentVoid / CashIn / CashOut / NoSale,
  reasons Change fund / Pickup / Expense / Other; a note is required for a no-sale and for a cash out that is not a
  pickup), `Reading` (X or Z; a Z checks present grand total = previous + net sales and stores the totals sequence
  range), `CashSettings` (key `cash`). Expected cash = starting fund + the sum of the shift's cash movements.
  `SeriesType` gains ZReading (the Z-counter), Shift and CashSlip. `TerminalTotalEntry.Sequence` numbers the totals
  so a Z covers exactly the entries after the previous Z. Permissions catalogue 7: `cash.shift`, `cash.in`,
  `cash.out`, `cash.no_sale`, `cash.close_other`, `cash.variance_over_limit`, `readings.x`, `readings.z`.
- **Application** (`Application/Cash`): `CashDrawer` (sales, voids, returns and utang payments refuse to run without
  an open shift when one is required, and write their drawer lines in the document's unit of work), `ShiftHandler`
  (status, open, cash in/out, no-sale, preview count, close with one approval for the strongest missing right,
  X so far, settings), `ReadingHandler` (Z check, Z, list, view, reprint marked `REPRINT`), `ReadingCalculator`
  (per payment method, per cashier, cash moves, over/short), slips `CS-…`, X numbers `X-<shift>`, Z numbers
  `Z-<counter>`. Everything is journaled, audited and queued in the outbox.
- **Differences from the plan:** drawer links are `cash_movements` rows that point at the document (sale, void,
  return, payment), not new `cash_session_id` columns on those tables; non-cash tenders are not counted at close
  (they come from the movements); the Z's breakdown by payment method comes from the movements of the shifts it
  covers. A Z is blocked while a shift is open, when there is nothing to report, or when today's Z was already
  taken; Home and the drawer screen show a reminder when an earlier day has no Z.
- **SQLite:** `cash_sessions` (one open per terminal via a filtered unique index) + `cash_count_lines`,
  `cash_movements`, `readings` (unique Z-counter per terminal); `terminal_totals.sequence` backfilled by the
  migration so the first Z after the upgrade covers older sales.
- **App 0.8.0:** Cash drawer screen (open shift, cash in/out, Open drawer, X so far, blind count by bills and coins or
  a total, over/short reason, cash settings), Readings screen (take Z, list, view, reprint), Drawer button and shift
  warning on the till, shift line and missed-Z reminder on Home, cash and reading types in the e-journal filter.

## How to test on the PC (task 7)

1. Pull and build (`git pull`, then `dotnet build src/Clients/UniversalPOS.App -f net10.0-windows10.0.19041.0`, then
   the same with `-t:Run`). Home shows Version 0.8.0 and "No shift open".
2. Tap **Sell**: the cart says no shift is open. Tap **Drawer**, keep ₱1,000 and tap **Open shift**.
3. Sell in cash, in GCash and on a customer's account; take an utang payment in cash; do a cash return.
4. On **Drawer**: cash out ₱500 "Pickup" (manager PIN), then **Open drawer** with a reason (manager PIN).
   Both print a slip.
5. **X-reading so far** prints the shift totals without closing.
6. Count the drawer ₱20 short (bills and coins or the total), **Check count**, enter a reason, **Close shift**.
   The X-reading prints with SHORT 20.00.
7. **X- and Z-readings → Take Z-reading** (manager PIN): Z-counter 1, net sales and the grand total match
   BIR records → Show totals. A second Z today is refused.
8. Next day: open a shift, sell, close, take the Z: Z-counter 2, previous grand total = yesterday's present one.

## Acceptance criteria (all must pass before Sprint 08)

- Build 0 warnings / 0 errors, all tests pass, CI green.
- A device upgraded from Sprint 06 keeps all its data; new permissions are added once.
- Expected cash always equals the starting fund plus every recorded cash movement of the shift (proven by tests).
- Z-readings: one per business day per terminal, Z-counter gap-free and never reset, totals equal the terminal totals
  since the previous Z, present grand total = previous grand total + net sales of the period, all shifts closed first.
- X- and Z-readings, cash slips and no-sale opens are in the e-journal; reprints are marked `REPRINT`.
- No mode exists that completes a sale without recording it; a no-sale drawer open never creates or hides a sale.
- Over/short is always recorded with a reason; over the threshold it needs a manager.

## Open questions for the owner

Defaults are used if you approve without answering.

1. **Shift required to sell?** Default: **yes**, the till asks to open a shift (with the starting cash) before the
   first sale.
2. **One drawer shared by all cashiers on a terminal, or one shift per cashier?** Default: **shared** (one shift per
   terminal; the X-reading shows sales per cashier). Per-cashier shifts mean a cash count at every hand-over.
3. **Blind count?** Default: **yes**: the cashier counts first, then sees expected and over/short.
4. **Cash out:** manager approval for every cash out (pickups, expenses)? Default: **yes**; cash in needs none.
5. **Z-reading:** by a manager, once per business day after all shifts are closed, and no Z on days without sales?
   Default: **yes** to all; whether zero-sales days need a Z goes to the tax-practitioner questions.
6. **Over/short threshold** for manager approval: default **₱100** (any over/short still needs a reason).
