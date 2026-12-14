# Sprint 08d — E-wallet, load and bills-payment services on Sell

Goal: the store can earn fees as a neighbourhood payment centre, the way many sari-sari stores already do with their
own phone: **GCash / Maya cash-in and cash-out, bank transfers, mobile load, GSAT/Cignal load, and electric, water and
other bill payments**. Every service is recorded with its fee, the cash drawer stays exact, and the owner sees how much
money sits in each e-wallet ("float") and how much the services earned.

Asked for by the owner on Dec 14, 2026 (after Sell tested well). App 0.12.0 (12). Migration `S8d_EServices`.
Permissions catalogue v9. Sprint 09 (backup/restore) follows.

## What this is, and what it is not

- The store does the transfer, load or bill payment in **its own** GCash/Maya/bank/load/bills app, as it does today.
  TindahanMate POS **records** it: who, what, how much, the fee, the reference number from the app's SMS, and the cash.
- **No direct connection to GCash, Maya, banks or load/bills networks.** Their agent APIs need business contracts and
  are not free; the owner's rule is free tools only. A later phase could add one if the owner signs up as an agent.
- The **principal** (the money being sent, loaded or paid) is the customer's money passing through. It is **not a sale**
  and never goes on a sales invoice, the grand total or VAT. Only the store's **fee** (and load commission) is income.

## Services (built-in list, owner can add, rename or hide)

| Kind | Examples | Customer gives | Store does | Drawer | Store wallet ("float") |
|---|---|---|---|---|---|
| **Cash-in** | GCash, Maya, GoTyme, ShopeePay | cash = amount + fee | sends amount from store wallet to customer's number | + amount + fee | − amount |
| **Cash-out** | GCash, Maya | sends amount to store's number | gives cash = amount − fee (or fee in cash) | − amount + fee | + amount |
| **Bank transfer** | InstaPay / PESONet to BDO, BPI, Landbank … | cash = amount + fee | sends from store bank/e-wallet app | + amount + fee | − amount (+ any bank charge) |
| **Mobile load** | Globe/TM, Smart/TNT, DITO, promos | cash = load price | loads from store's load wallet | + price | − cost (price − commission %) |
| **TV/Internet load** | GSAT, Cignal, Converge prepaid | cash = price | same as load | + price | − cost |
| **Bills payment** | Electric cooperatives (e.g. BATELEC, MERALCO, VECO), water districts, internet, Home Credit, SSS/Pag-IBIG | cash = bill + fee | pays bill in store's bills app | + bill + fee | − bill |

Built-in provider list is seeded once (like the Sprint 08b brands); unused ones can be hidden.

## Screens

1. **Sell › Services** button (next to Held carts and Sales) opens a services panel with big tiles by kind:
   Cash-in, Cash-out, Bank transfer, Load, Bills. Tap a tile → choose provider → enter:
   customer's mobile/account number, customer name (optional; required for bills over the configured amount),
   amount, the **fee is filled in from the fee table** (editable within limits), the **reference number** from the
   app's confirmation, and for cash-out a **"Money received in our wallet"** tick (cash-out can't be saved without it).
   Shows "Collect ₱1,020.00" or "Give ₱980.00" in big numbers, then **Done** prints a slip.
2. **Service slip** (receipt printer): store name, service, provider, masked number (•••• 4567), amount, fee, total
   collected/given, reference number, date/time, cashier, "SERVICE ACKNOWLEDGEMENT — keep for your records".
   The fee's own sales document is printed per question 2.
3. **Services › Wallets** (managers): each store wallet (Store GCash, Store Maya, BDO account, Load wallet, Bills app)
   with its running balance, **top up** (from drawer, from bank, from owner), **withdraw to cash**, and **reconcile**
   ("app shows ₱12,345.00" → difference recorded with a reason). Low-balance warning on Home's "Needs attention".
4. **Services › Fees**: fee table per service (brackets, e.g. ₱1–500 → ₱10, ₱501–1,000 → ₱20, then ₱10 per ₱500, or a
   percentage with a minimum), and load commission % per load provider. Effective-dated, like the discount rules.
5. **Services history**: list and search (reference, number, date), same-day **void** with manager approval (reverses
   drawer and wallet lines; never deletes). Customer's number shown masked; full number only for managers.
6. **Reports**: services income (fees + commissions) per day/provider, volume, wallet balances; X/Z-readings show
   service cash in/out as their own drawer lines so the cash count still balances.

## Rules and design

- New tables: `service_providers`, `service_fee_rules` (effective-dated), `service_wallets`,
  `service_wallet_ledger` (append-only, `balance_after`, like the utang ledger), `service_transactions` (immutable;
  void = new reversing row). Each written with its `sync_outbox` row in one transaction. UUIDv7, tenant/branch/
  terminal/user on every row.
- Drawer: new `CashMovementKind` values `ServiceIn` / `ServiceOut` linked to the service transaction, so Cash drawer,
  blind count and X/Z include them. Shift must be open (same rule as selling).
- Customer mobile/account numbers are personal data: AES-GCM field encryption (as for beneficiaries), shown masked,
  kept for the records retention period, included in a data-subject export.
- Permissions: `services.sell` (cashiers), `services.void` (managers, approval), `services.manage` (wallets, fees,
  providers). Over-limit fee edits need approval.
- Money is `decimal` / scaled long as everywhere; fees and commissions are configuration, never constants.
- Not in a goods cart: a service is its own quick transaction, so the principal can never end up on a sales invoice.

## Tasks

- [x] 1. Domain + migration `S8d_EServices`: providers (seeded), fee rules, wallets + ledger, transactions, voids; tests.
- [x] 2. Application: ServiceHandler (quote fee, record, void with approval), WalletHandler (top up, withdraw,
  reconcile), drawer integration, permissions v9, outbox events; unit + SQLite tests.
- [x] 3. App: Sell › Services panel, slip printing, Wallets, Fees, History; Home low-float warning.
- [x] 4. Reports and X/Z lines; CSV export of services.
- [x] 5. Docs (DATABASE, SECURITY, COMPLIANCE-PH tax question), CHANGELOG 0.12.0 (minor), CI green.
- [x] 6. PC run (owner): **passed Dec 14** ("e wallet also tested"). 7. Android phone/Z108 run: open.

## Status

**Approved with all defaults (Dec 14) and built.** Design notes:

- Wallets, providers, fee table and commissions live in versioned `business_settings` (key `services`) instead of
  separate provider/fee tables; balances in `service_wallets` + `service_wallet_ledger`.
- The fee sale is made inside the service's unit of work through `CheckoutHandler.CompleteCoreAsync` (trusted price:
  the fee comes from the fee table; a lower fee needs `services.manage`).
- Reference number is required except for load; the customer's number is required for every service.

### PC / phone test (task 6–7)

1. Open a shift with ₱2,000. Menu › E-wallet & bills (or Sell › E-wallet & bills).
2. Cash-in GCash ₱1,000 to 0917 123 4567, ref TEST1: screen shows "Collect ₱1,020.00"; Done prints the slip and a
   ₱20 Service fee sale. Cash drawer expected = ₱3,020.
3. Cash-out Maya ₱500: can't save until "Money received in our wallet" is ticked; shows "Give ₱490.00".
4. Bills › Electric cooperative ₱1,500: fee ₱15.
5. Wallets & fees: Store GCash shows −₱1,000 (no top-up yet). Top up ₱5,000 from outside; reconcile to the app.
6. History: void the bill (manager PIN): drawer and wallet go back, fee sale shows voided.
7. Close the shift: X-reading shows Services cash in/out and the count balances. Reports › Services income.

## Questions for the owner

Defaults are used if you approve without answering.

1. **Fee table.** Default: cash-in/cash-out/bank transfer **₱10 per ₱500 or part of it** (₱1,000 → ₱20, ₱1,500 → ₱30),
   bills **₱10 flat** up to ₱1,000 then ₱5 per extra ₱500, load **no fee** (earn the load wallet commission). All editable.
2. **Fee on a sales document.** Default: the fee is recorded as a **sale of a "Service fee" item** (VAT per the
   business settings) so it is in the sales series, grand total and Z-reading; the principal never is. This is safest
   for BIR, but a tax practitioner should confirm it (added to COMPLIANCE-PH.md). Alternative: keep fees off the
   sales series as other income.
3. **Wallet balances.** Track each store wallet's float with top-ups and reconciliation? Default: **yes**.
4. **Customer's number.** Keep the full mobile/account number (encrypted, shown masked) or only the last 4 digits?
   Default: **full, encrypted** (needed when a transfer goes to the wrong number).
5. **Cash-out fee.** Deduct the fee from the cash given (customer sends ₱1,000, gets ₱980) or collect it on top?
   Default: **deduct**.
6. **Who can do services.** Default: **cashiers can**; voids and wallet/fee changes need a manager.
