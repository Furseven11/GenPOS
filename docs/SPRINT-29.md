# Sprint 29: unpaid deliveries on the owner portal

The owner said yes on Dec 29, 2026: a delivery received on the portal can be unpaid or partly paid, and what is owed is recorded at that branch.
Change class: **minor**. Migration `S29_PortalPayables` (cloud only), no new package, no app update.

## What the owner sees

- **Receive delivery** asks for the payment: *Paid in full* (as before, nothing in the supplier's account), *Not paid yet* or *Partly paid* with the
  amount paid. The due date is typed, or comes from the supplier's days to pay. An unpaid delivery needs a supplier from the list and the costs.
- **The supplier's page** shows what each branch owes, the latest 30 deliveries and payments, and has *Record a payment*. A payment entered on the portal can
  be taken back; one made on a counter is voided there.
- **Cancelling a delivery** takes its debt back. What was paid stays as an advance, as on a counter.
- The *Payables* report counts these lines with the counters' own.

## How it is stored

The same append-only `reporting.supplier_ledger` as the counters' uploads (`Delivery`, `Payment`, `DeliveryReversal`, `PaymentReversal`). Portal lines also
have `document_id`, `reversal_of_id`, `note` and `posted_by`. The debt is written in the same transaction as the stock. One line can be taken back once
(unique index), and a form sent twice is saved once. `tm_portal` may insert, never change or delete.

## Limits

- Counters don't download supplier accounts (step 3 of the shared stock plan), so a portal delivery's debt shows on the portal, not on the counter. A
  payment made on a counter still lowers it on the portal; on the counter itself it reads as an advance.
- Money out of a drawer is recorded on that counter, so its cash count stays right.

Tests: `PortalManagementPagesTests.Payables`.
