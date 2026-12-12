# Sprint 05b — Customers and credit (utang)

Goal: the store can **sell on credit (utang) with no internet**. The cashier picks a customer at the till, charges
all or part of the sale to the customer's account (with an optional downpayment), and the app checks the
customer's credit limit. Later the customer pays in full or in part, by any method, and gets a payment slip. The
owner sees each customer's balance, a statement of account, aging and the top debtors. Every charge, payment and
reversal is an append-only ledger line: nothing is edited or deleted.

This is roadmap **Phase 4a+** (`docs/ARCHITECTURE.md` §8, row 6), added from `docs/REFERENCE-BIGASAN-AGRIVET.md` §6
item 3, which the owner approved. It replaces the spreadsheet's *Customers* and *Credits & Payments* sheets and
fixes their weak points: customers keyed by ID (not by name), no edits or deletes of history, and a payment larger
than the balance shows as an **advance** instead of a negative utang.

**Not in this sprint:** buyer TIN/address on BIR invoices and SC/PWD beneficiary records (Sprint 06, which reuses
these customers); interest or penalties on overdue utang (unless you ask for them, question 1); cash sessions and
X/Z readings (Sprint 07); sync of customers between stores (server phase). Receipts and payment slips keep the
`NOT AN INVOICE — SYSTEM NOT YET REGISTERED WITH BIR` header and never say "Invoice" or "Official Receipt".

## Status

**Approved Dec 12, 2026** with the default answers to all six questions (no interest; manager override over the
limit; cashiers charge within the limit; new customers start at ₱0 limit; opening balances by hand and by CSV;
"PAYMENT SLIP" wording pending the tax practitioner). **Built Dec 12** (app 0.6.0): tasks 1–6 and 9 done; task 7
(owner's PC run) passed on Dec 13 (more real-store testing to follow); task 8 (Z108) is open. Sprint 05 passed its PC check on Dec 12; real-store testing continues
in parallel. Standing rule: no paid tools or subscriptions.

## Design summary

| Area | Design |
|---|---|
| Customers | Code (auto `C0001`, editable once), name (required), phone, address, notes, **credit limit** (₱, 0 = cash only), **terms** in days (optional), active/blocked. Only what credit needs (Data Privacy Act minimisation): no ID numbers or birthdays. Search by name, code or phone. A customer can be deactivated but never deleted once it has ledger lines. Customer master data is account-wide (shared by stores later through sync); balances are per store. |
| Customer ledger | Append-only `customer_transactions`: **Charge** (from a credit sale), **Payment**, **Charge reversal** (when a credit sale is voided), **Payment reversal** (voided payment), **Adjustment** (manager only, with a reason, e.g. opening balance from the spreadsheet). Each line: customer, store, device, user, amount, reference (sale or payment number), occurred_at. `customer_accounts` holds the running balance per customer and store, updated in the same transaction (like stock balances). |
| Charge at the till | New payment method **Charge to account (Utang)**. It needs a selected customer; the cashier can still take a downpayment in cash/GCash first (split tender). The charged part is written as a Charge line together with the sale, stock movements, outbox event and audit, in one transaction. |
| Credit limit | Before completing, the app checks **balance + new charge ≤ limit**. Over the limit, or a blocked customer, or a customer past due (if terms are set): **manager approval** (`customers.credit_over_limit`). The reason and approver are kept on the charge line. |
| Payments (collection) | From the customer screen or the till: amount, method (Cash, GCash, ... with reference rules from Sprint 05), remarks. Full or partial. Payments are applied to the **oldest charges first** (for aging). Paying more than the balance leaves an **advance** (shown as "Advance ₱500", not as a negative utang) that the next charge uses automatically. Each payment gets its own number (`PAY-…`) and prints a **payment slip**. |
| Corrections | A credit sale voided under the Sprint 05 rules writes a Charge reversal automatically. A payment can be voided the same day by a manager (`customers.payment_void`), which writes a Payment reversal. Nothing is ever updated or deleted. |
| Receipts | A credit sale's receipt shows **Charged to account**, the customer, and the **balance after this sale**. The payment slip shows the customer, amount, method, previous balance, new balance (or advance) and the `NOT AN INVOICE` header. Reprints follow Sprint 05 (`REPRINT`, permission, audit). |
| Statement of account | One customer, a date range, filter All / Charges only / Payments only: opening balance, each line with running balance, totals, closing balance. Shown on screen and printable on the receipt printer (48/32 columns). Export to CSV. |
| Balances and aging | Customer list with balance, limit, available credit, last payment date, and **aging** of unpaid charges: Current, 1–30, 31–60, 61–90, over 90 days (from the due date if terms are set, else from the charge date). **Top debtors** (top 10 by balance) on the list and as a Home card for managers. |
| Opening balances | Customers with existing utang from the spreadsheet: enter an opening balance per customer as an Adjustment (manager), or import a CSV of customers with code, name, phone, credit limit and opening balance (all-or-nothing, like the product import). |
| Permissions | New: `customers.view` (Cashier, Manager, Admin), `customers.manage` (add/edit customers; Cashier may **add** a customer at the till with name and phone, editing limits needs Manager), `customers.charge` (sell on credit within the limit; Cashier, Manager), `customers.credit_over_limit` (approvable), `customers.payment` (take payments; Cashier, Manager), `customers.payment_void` (approvable), `customers.adjust` (Manager, Admin). Existing installs get them once (catalogue version 5). |
| Speed | Customer search under 100 ms with 5,000 customers; a credit sale still completes under 300 ms; statement of a year of activity under 500 ms. |

### Database changes (SQLite migration `S5b_Customers`, additive)

`customers` (code unique per tenant, name, phone, address, notes, credit_limit, terms_days, status),
`customer_accounts` (customer, branch, balance, advance, last_payment_at), `customer_transactions` (type, amount,
reference type/id/number, reason, approved_by, occurred_at), `customer_payments` (number unique per device,
method, amount, reference, tendered, change, status), `customer_payment_voids`, and `sales.customer_id` (nullable;
the existing free-text customer name stays as the snapshot). Indexes: (branch, customer, occurred_at) on
transactions; name and phone on customers. Charges, payments, reversals and adjustments each write an outbox event.

### Affected projects

Domain (customer, ledger, aging, credit-limit rule, payment allocation), Application (customer handler, credit at
checkout, payments, statement and aging queries, CSV import), Infrastructure.Sqlite (configurations, repositories,
migration), App (Customers list and details, add/edit, payment screen and slip, statement, top debtors card,
customer picker and "Charge to account" on the till), tests. No new NuGet packages expected.

## Tasks

- [x] 1. **Domain.** Customer, ledger lines, account balance with advance, payment allocation oldest-first, aging
        buckets, credit-limit check. Unit tests.
- [x] 2. **Application.** Customers (add, edit, deactivate, search), charge at checkout in the sale's transaction,
        limit approval, payments and payment void, adjustments, statement, aging and top debtors, CSV import.
        Permissions and the one-time upgrade.
- [x] 3. **Receipts.** Credit sale lines (charged, balance after), payment slip, statement printout; compliance
        test (no "Invoice" / "Official Receipt").
- [x] 4. **Infrastructure.Sqlite.** Configurations, repositories, migration `S5b_Customers`; upgrade test from
        S5; rollback test (a failed credit sale writes no charge); performance tests.
- [x] 5. **App screens:** Customers (list with balance, aging, top debtors), customer details (ledger, statement,
        Take payment), add/edit customer, payment screen and slip, till customer picker and "Charge to account",
        Home top-debtors card.
- [x] 6. **Tests and build.** Unit and integration tests; view models compile-checked; CI green.
- [x] 7. **Run on the owner's PC** (Dec 13; real-store testing continues). Add a customer with a ₱5,000 limit; sell ₱3,000 on credit with ₱500 down;
        try a sale over the limit (manager approval); take a partial payment by GCash; void a credit sale (balance
        goes down); pay more than the balance (advance); statement and aging are right.
- [ ] 8. **Z108 (next branch visit).** Customer picker and payment slip on the portrait screen and printer.
- [x] 9. Docs: `DATABASE.md` S5b marks, `CHANGELOG.md` 0.6.0 (minor), `COMPLIANCE-PH.md` question on credit sales
        and collections, files changed.

## As built

- **Domain** (`Domain/Customers`): `Customer` (versioned master data), `CustomerAccount` (balance per customer and
  store; `Post` adds a ledger line and moves the balance, so the two never drift), `CustomerTransaction` (signed
  amounts with `balance_after`; sign checked per type; adjustments need a reason; reversals name the line they
  reverse), `CustomerPayment` / `CustomerPaymentVoid`, `CustomerAging` (reversals cancel their own line, other
  credits pay the oldest charges first, leftover credit is the advance) and `CreditRules` (over limit, blocked,
  past due). `Sale.CustomerId` and `Sale.ChargedAmount`; the built-in payment method `ACCOUNT` ("Charge to account")
  is not part of the configurable list. Permissions catalogue version 5 adds eight `customers.*` keys (one more than
  planned: `customers.add`, so cashiers can add cash-only customers while `customers.manage` sets limits).
- **Application** (`Application/Customers`): `CustomerLedgerService` (credit check and posting, shared by the
  till, payments and adjustments), `CustomerHandler` (add, edit, picker search, list, details with aging, summary
  with top debtors, statement), `CustomerPaymentHandler` (payments, payment slips, same-day payment void,
  adjustments), `CustomerCsvImporter` (all or nothing, opening balances), `CustomerDocuments` (payment slip,
  statement printout and CSV, credit lines on the sale receipt). `CheckoutHandler` charges the account inside the
  sale's unit of work, reverses the charge on a void, and folds the credit right into the sale's single approval
  (strongest first: `customers.credit_over_limit`, then the price and discount rights).
- **SQLite**: migration `S5b_Customers` (`customers`, `customer_accounts`, `customer_transactions`,
  `customer_payments`, `customer_payment_voids`, `sales.customer_id`).
- **App**: Customers (search, with-utang-only sorted by balance, totals by age, top debtors, add, CSV import),
  Customer (balance or advance, limit and available credit, aging, history with Void on today's payments, Take
  payment with slip preview and print, Statement with dates, filter, print and CSV, Edit, Adjust balance), Customer
  edit, till customer box (Find / New / ✕) with "Charge to account" in the payment methods when a customer is
  chosen, Home button and managers' utang card.
- **Tests**: Domain 120 (8 new), Application 114 (13 new customer tests), Infrastructure SQLite 45 (credit sale,
  payment and voids round trip with balance = ledger; a failed credit sale writes nothing; upgrade from S5 adds
  tables and permissions once; 5,000-customer search under 100 ms and a year's statement under 500 ms).

## How to test on the PC (task 7)

1. `git pull`, rebuild, run. Home shows **Version 0.6.0** and a **Customers and utang** button.
2. **Customers → Add customer**: Juan, phone, credit limit **5000**, terms empty. Save.
3. **Sell** → add 60 KG of rice (₱3,000). In the customer box type `juan` → **Find** → tap Juan. The line shows what
   he owes and can still charge.
4. **Pay** → Cash **500** → **Add** → choose **Charge to account** (it fills 2,500) → **Complete sale**. The receipt
   shows "Charged to account 2,500.00" and "Balance after sale 2,500.00".
5. New sale for Juan of ₱3,000 all on account: the manager approval screen appears (over the ₱5,000 limit).
6. **Customers → Juan → Take payment**: GCash 1,000 with a reference → the payment slip shows the new balance.
   Then Cash 5,000 with cash received 5,000: the balance turns into an **Advance**.
7. **History**: tap **Void** on today's cash payment (manager approval): the balance goes back up.
8. **Sales** → open the first credit sale → **Void sale**: Juan's utang goes down by the charged amount.
9. **Statement of account**: last month to today → Show, Print, Save as CSV. **Customers** shows the totals by age
   and the top debtors; Home shows the utang card for managers.
10. Optional: in the till tap **New** to add a customer as a cashier (no limit), and **Customers → Import customers
    (CSV)** with columns `code,name,phone,address,notes,credit_limit,terms_days,opening_balance`.

## Acceptance criteria (all must pass before Sprint 06)

- Build 0 warnings / 0 errors, all tests pass, CI green.
- A device upgraded from Sprint 05 keeps all its data; new permissions are added once.
- A credit sale writes the sale, stock movements, the charge line, the balance, outbox events and audit in one
  transaction; a failure writes nothing (proven by tests).
- Ledger lines are never changed or deleted; voids and corrections are reversal lines; the balance always equals
  the sum of the ledger (proven by tests).
- Over-limit charges need the permission or a manager's approval; overpayments show as an advance, never as a
  negative utang.
- Selling on credit and taking payments work with the internet off.

## Open questions for the owner

Defaults are used if you approve without answering.

1. **Interest or penalties** on overdue utang? Default: **none**; optional terms in days per customer only
   affect aging and the past-due warning.
2. **Over the credit limit:** manager approval (default) or a hard block that nobody can override?
3. **Who may sell on credit:** cashiers within the limit (default), or managers only?
4. **Adding customers at the till:** cashiers may add a new customer with name and phone (default); credit limits
   are set by a manager. Default credit limit for a new customer: **₱0** (cash only until a manager sets it)?
5. **Existing utang from your spreadsheet:** enter opening balances per customer, or import a customer CSV with
   opening balances (both are planned; tell me if you don't need the CSV).
6. **Payment slip wording:** default header "PAYMENT SLIP" plus `NOT AN INVOICE — SYSTEM NOT YET REGISTERED WITH
   BIR`. The final wording for collections of utang under RR 7-2024 is a question for your tax practitioner and
   is added to `docs/COMPLIANCE-PH.md`.
