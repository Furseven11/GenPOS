# Sprint 49: the ten BIR gaps

A check of the whole app against the BIR's rules on Jan 2, 2027 (RMO 24-2023, RR 7-2024, RR 16-2018, RMC 112-2026) found ten gaps. The owner approved fixing all of them ("Ok proceed").
App **0.50.0 (61)**, on top of docs/SPRINT-48.md. Change class: **major** (receipts, readings and reports change; nothing is accredited yet, so no re-accreditation is needed now).
SQLite migration `S49_BirGaps` (adds 4 columns and a table, changes no existing row). No server migration, no new package.

## What already exists stays as it is

Sales, numbers, series, grand totals, Z-counters and old readings are not touched. An old reading prints again in its old layout. A counter without BIR details keeps its receipts:
`NOT AN INVOICE` and the same totals.

## The ten gaps

| # | Gap | Now |
|---|---|---|
| 1 | No withholding tax line | Registered receipts print "Less: Withholding Tax" |
| 2 | Selling went on after the Z | The Z closes the day, see *Business day* |
| 3 | "THIS DOCUMENT IS NOT VALID FOR CLAIM OF INPUT TAX" missing | On void, return, payment, deposit and service slips, statements, and every document of a non-VAT seller |
| 4 | Non-VAT layout | No VAT lines; "Sales subject to percentage tax" and "Exempt sales"; *Pays percentage tax* switched off prints EXEMPT |
| 5 | Thin X/Z-readings | Discounts per type (SC, PWD, NAAC, solo parent, MOV, other), VAT adjustments, net after voids and returns |
| 6 | Reports without the annex columns | *Reports › BIR*: summary (E-1), senior, PWD, athlete and solo parent books (E-2 to E-5) with full ID and TIN, and a header with seller, MIN, serial, version, user and time |
| 7 | No record of a handwritten replacement | *Sale details › Handwritten copy*; deducted in the summary, with its own report |
| 8 | Activity log without user and values, not printable | Shows both, exports as CSV or TXT, prints |
| 9 | Dates and branch codes of the BIR details not enforced | Accreditation and PTU dates, and TINs of 14 digits (9 + 5-digit branch code), are needed before the registered layout starts |
| 10 | *Clear registration* could unlock a counter | See *BIR details* |

## Business day

- One Z = one business day. A shift belongs to the day it was opened, also past midnight.
- After today's Z, this counter can't sell, void, return, take a payment or open a shift until the next day. Setting the clock back doesn't help. A Z already taken today before the
  update counts.
- Each missed day gets its own Z, also while today's shift is open. Those don't close today.
- A registered counter must close a shift within 24 hours.

## BIR details

- Once registered receipts were printed, clearing asks for the reference of the BIR's cancellation letter. Then the counter can't sell until complete new details are saved, so it can
  never fall back to unregistered receipts. Test details that printed nothing clear freely.

## Handwritten copy (RR 16-2018)

For a buyer who needs a handwritten document: take the printed receipt back, attach it to the booklet's copy and enter the booklet's number, date and a reason. Needs the right to void, or a
manager. The sale stays in the series, the drawer and stock. It can't be voided afterwards. A later return is not deducted twice.

## Design

- `CashSupport` owns the open day; `CheckoutHandler`, `ShiftHandler`, `CashDrawer` and `ReadingHandler` ask it. `ReadingBreakdownBuilder` fills the new part of a reading, stored with it.
- `HandwrittenDocumentHandler` writes `manual_invoices`, its outbox event (`compliance.manual_invoice.recorded`, kept by the server, not shown yet) and the log line in one transaction.
- `BirReportsHandler.Annexes` makes E-1 to E-5. Wide reports print on the receipt printer as one block per row.
- The child's name and birth date for the solo parent book are optional and encrypted like the ID number.

## Owner's test

1. Sell one item. The receipt looks as before.
2. Close the shift, *Readings*, take the Z. Read the question, confirm. Try to sell: the app says the day is closed. **Do this at real closing time**, because that counter stays closed until tomorrow.
3. Next day: open a shift and sell.
4. *Reports › BIR*: open the sales summary of this month and export it.
5. *Activity log*: see names and values, export.
6. Don't enter made-up BIR details on a live counter.

## Not done

- A lock that keeps an accredited version from being updated without a new accreditation: waits for the owner's decision.
- Questions for the tax practitioner are in docs/COMPLIANCE-PH.md.
