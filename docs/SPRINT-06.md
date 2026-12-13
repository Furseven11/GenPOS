# Sprint 06 — BIR controls: invoice series, returns, grand total, e-journal, special discounts

Goal: every sale, void and return gets the **numbering, totals and records the BIR expects of a POS**, so the
terminal is ready for accreditation and the PTU without a redesign. The rules come from `docs/COMPLIANCE-PH.md`
§1–3 and §5–7. Nothing here makes the app print "Invoice" yet: that switches on only when the terminal's BIR details
(accreditation number, PTU, MIN, serial) are entered, and the owner does that only after accreditation (roadmap
Phase 12).

This is roadmap **Phase 4b** (`docs/ARCHITECTURE.md` §8, row 7). It builds on Sprint 05 (sales, voids, reprints) and
Sprint 05b (customers, which now also hold buyer details and special-discount beneficiaries).

**Not in this sprint:** cash sessions, cash in/out, X- and Z-readings and the Z-counter (Sprint 07; this sprint keeps
every total they need); backend reports beyond the e-journal export and the discount register (Sprint 08); e-invoicing
to the BIR EIS (design-ready only, §4); sync of these records (server phase).

## Status

**Approved Dec 13, 2026** with the default answers to all six questions (VAT-registered; SC, PWD and the 5 % BNPC
discount on, Solo Parent/NAAC/MOV off; 30-day returns with cash, original method or customer account, always with a
manager; one series for cash and charge sales; buyer details from ₱1,000; practitioner questions in
`COMPLIANCE-PH.md` §3). **Built Dec 13** (app 0.7.0): tasks 1–6 and 9 done; task 7 (owner's PC run) passed on Dec 13;
task 8 (Z108) is open. Standing rule: no paid tools or subscriptions.

## Design summary

| Area | Design |
|---|---|
| Terminal registration | A **BIR registration** screen per terminal (device): seller registered name, address, VAT/non-VAT, TIN + 5-digit branch code, supplier (the owner as pseudo-supplier) name, address, TIN, accreditation number and validity, PTU number and date, MIN, machine serial, extra footer lines. Effective-dated and audited; needs `settings.edit` and a manager. **Until all required fields are entered, documents keep the `NOT AN INVOICE — SYSTEM NOT YET REGISTERED WITH BIR` header** and the word "Invoice" is never printed (existing compliance test stays). |
| Invoice series | One **gap-free, zero-padded series per terminal** (e.g. `00000001`), assigned to every completed sale in the same transaction as the sale, never reused, never restarted. Separate series for **voids** and for **returns/refunds**; both print and store the original invoice number. Today's `SAL-…`/`VOD-…` numbers stay as internal references. After a lost database the terminal must not issue a number until the last numbers, grand total and counters are restored (a "restore first" lock; restore itself comes in Sprint 09). |
| Charge vs cash | Credit sales (Sprint 05b) are titled **Charge** and cash sales **Cash** in the document title once registered; one series for both by default (question 4). Collections of utang keep the `PAYMENT SLIP` until the tax practitioner says otherwise. |
| Returns and refunds | From a sale (any day within a configurable window, default **30 days**): choose lines and quantities to return, reason, refund method (cash, the original method, or credit to the customer's account for credit sales). Writes a **return document** in its own series referencing the original invoice, stock back through the ledger (or to a "damaged" adjustment if the item can't be resold), the refund payment and, for credit sales, a customer ledger reversal. Manager approval (`sales.return`). Exchanges = return + new sale. Originals are never changed. |
| Grand total and counters | Per terminal, **non-resettable accumulated grand total** (gross sales), plus running totals of voids, returns, discounts by type, VATable / VAT / exempt / zero-rated sales, and invoice/void/return counters, updated in the same transaction as each document. Stored as an append-only `terminal_totals` ledger with a projection, so Sprint 07's X/Z readings just read them. |
| E-journal | Every printed document (sale, void, return, reprint, payment slip, statement, later X/Z) is stored as its exact text in an **append-only, hash-chained e-journal**, at the moment it is issued, whether or not a printer is attached. Viewer with date/number search and **export to TXT and CSV** per day or range. A broken chain shows as an integrity error. |
| Special discounts | A **rules engine** in versioned configuration (`business_settings` key `discounts`): type, rate, VAT exemption, which items qualify (by product flag), caps (amount per week), required beneficiary fields, effective dates. Seeded defaults (to confirm with the tax practitioner): **Senior Citizen** and **PWD** 20 % + VAT exemption on qualified items (medicines and other items flagged "SC/PWD 20 %"); **SC/PWD basic necessities and prime commodities** 5 % without VAT exemption, up to **₱2,500 of purchases per week (₱125 discount)** under DTI-DA-DOE JAO 24-02 (from Mar 25, 2024), on items flagged "BNPC" such as rice, cooking oil, sugar; **Solo Parent**, **NAAC** and **MOV** present but switched off until confirmed. **No double discount**: one 20 % per person per transaction. |
| Beneficiaries | Applying a special discount asks for the beneficiary: name, ID type and number (OSCA, PWD ID, solo parent ID, …), optional TIN; kept as **beneficiary records** linked to the customer if one is chosen. ID numbers and TINs are **field-level encrypted (AES-GCM, key in SecureStorage)** as SECURITY.md requires; PWD status is sensitive personal information. The weekly BNPC cap is checked from this terminal's beneficiary history (other terminals once sync exists). The document shows the discount and the VAT exemption separately and a **signature line**. |
| Buyer details | For sales at or above the configurable threshold (default **₱1,000** to a VAT-registered buyer), the till asks for the buyer's registered name, address and TIN (from the customer record if chosen; TIN encrypted). Always available on request. |
| Product flags | Product screen gets **SC/PWD 20 % qualified** and **Basic necessity / prime commodity (BNPC)** switches and an optional "not returnable" flag; CSV import/export gets the columns. |
| Discount register | Per type and date range: invoice no., date, beneficiary name and ID (shown masked), gross, discount, VAT exemption; export CSV, for the tax-deduction claims. |
| Permissions | New: `sales.return` (approvable), `sales.special_discount` (Cashier: apply SC/PWD with the beneficiary details), `bir.settings` (registration screen; Owner/Admin, approvable), `ejournal.view` / `ejournal.export` (Manager, Admin). Catalogue version 6. |
| Speed | A sale with a special discount still completes under 300 ms; e-journal append under 20 ms; exporting a month of e-journal under 3 s. |

### Database changes (SQLite migration `S6_BirControls`, additive)

`terminal_registrations` (effective-dated BIR details per device), `document_series` (terminal, series type
Invoice/Void/Return, last number; updated in the document's transaction), `sales.invoice_number`, `sale_voids.series_number`,
`sale_returns` + `sale_return_lines` + `sale_return_payments`, `terminal_totals` (append-only increments) and
`terminal_total_balances` (projection, incl. grand total), `ejournal_entries` (terminal, sequence, document type and
number, text, hash, previous hash, occurred_at), `discount_beneficiaries` (type, name, encrypted ID and TIN, customer),
`sale_special_discounts` (sale, line, type, base, discount, VAT exemption, beneficiary), product flags
(`sc_pwd_qualified`, `bnpc`, `returnable`), `customers.tin_encrypted` and `customers.registered_address`.

### Affected projects

Domain (series, return document, totals, special-discount rules and computation, beneficiary), Application
(numbering in checkout/void/return, return handler, discount rules and caps, e-journal writer and export, registration
settings, discount register), Infrastructure.Sqlite (configurations, migration, field encryption with AES-GCM),
App (BIR registration, return screen, special discount and buyer details at the till, e-journal viewer/export,
product flags, discount register), tests. **No new NuGet packages expected** (AES-GCM and SHA-256 are in .NET).

## Tasks

- [x] 1. **Domain.** Series numbers, return document (partial quantities, refund methods), terminal totals and grand
        total, discount rules (rate, VAT exemption, qualification, weekly cap, no double discount) and their
        computation on lines, beneficiary. Unit tests, including the BIR worked examples for SC/PWD.
- [x] 2. **Application.** Numbering inside sale/void/return transactions; return and refund (stock back, customer
        reversal for credit sales); special discounts at checkout with beneficiary records; buyer details threshold;
        BIR registration settings and the "registered" switch; e-journal writer for every issued document; export;
        discount register. Permissions and the one-time upgrade.
- [x] 3. **Documents.** Registered layout (title, seller and supplier blocks, PTU/MIN/serial footer, invoice number,
        VAT breakdown, SC/PWD lines, signature line, buyer block) and the unregistered layout (unchanged header);
        void and return documents referencing the original; compliance tests for both.
- [x] 4. **Infrastructure.Sqlite.** Configurations, migration `S6_BirControls`, AES-GCM field encryption for ID numbers
        and TINs; upgrade test from S5b (existing sales keep their numbers; series start after them); rollback test
        (a failed sale uses no invoice number and adds nothing to the grand total); hash-chain test; speed tests.
- [x] 5. **App screens:** BIR registration (settings), Return items (from sale details), special discount and buyer
        details on the till, e-journal viewer and export, discount register, product flags.
- [x] 6. **Tests and build.** Unit and integration tests; view models compile-checked; CI green.
- [x] 7. **Run on the owner's PC.** Sell, void and return with the series numbers; apply an SC discount to a medicine
        and the 5 % BNPC discount to rice up to the weekly cap; buyer details above ₱1,000; e-journal shows every
        document and exports; grand total only grows; enter test BIR details on a test install and see the registered
        layout (then remove them; real details only after accreditation).
- [ ] 8. **Z108 (next branch visit).** Return screen and special discount on the portrait screen and printer.
- [x] 9. Docs: `DATABASE.md` S6 marks, `CHANGELOG.md` 0.7.0 (**minor** now; after accreditation changes like these
        would be major), `COMPLIANCE-PH.md` status, `SECURITY.md` field encryption, files changed.

## As built

- **Domain** (`Domain/Compliance`, `Domain/Sales`): `DocumentSeries` (Invoice / Void / Return per device, 10 digits),
  `TerminalRegistration` (append-only, effective-dated; `IsComplete` only when every required field is filled),
  `TotalsDelta` / `TerminalTotalEntry` / `TerminalTotalBalance` (grand total = accumulated net sales; it never goes
  down — voids and returns have their own totals), `ComplianceSettings` + `SpecialDiscountRule` (key `discounts`),
  `SaleMath.Compute` with a `SpecialDiscountRequest` (SC/PWD: base = price ÷ 1.12, VAT exemption = price − base,
  discount = 20 % of base, recorded as VAT-exempt sales; BNPC: 5 % on purchases up to the weekly cap left, VAT on the
  net), `DiscountBeneficiary`, `SaleReturn` (pro-rata refunds; the last return of a line refunds exactly what is
  left). Permissions catalogue 6.
- **Application**: `ComplianceService` (series, totals, e-journal, protection), `SpecialDiscountResolver`
  (beneficiary by encrypted-ID lookup, weekly cap from this terminal's history), checkout/void/reprint/payment slips
  write the series number, totals and e-journal entry in the document's unit of work; `ReturnHandler` (preview,
  return, return slip); `BirRegistrationHandler`, `ComplianceSettingsHandler`, `EJournalHandler` (list, TXT/CSV
  export, chain check, totals), `DiscountRegisterHandler`; registered and unregistered layouts in `ReceiptBuilder`
  (the layout follows the registration in force at the document's time, so old sales keep theirs).
- **SQLite**: migration `S6_BirControls` (see `DATABASE.md`), `FieldProtector` (AES-256-GCM + HKDF + HMAC lookup),
  `EJournal` (SHA-256 chain per device).
- **App**: till "SC / PWD discount" (type, name, ID, optional TIN; ✕ removes it) and the buyer-details prompt from
  ₱1,000; sale screen shows the series number, special discount and returns, with **Return items**, **Print void
  slip** and reprint of return slips; **Return items** screen; **BIR registration and SC/PWD discounts** screen;
  **BIR records** screen (totals, e-journal list/export/check, discount register); product switches. No App file
  contains the word "invoice" (compliance test).
- **Tests**: Domain 136 (16 new), Application 125 (11 new compliance tests), Infrastructure SQLite 51 (6 new: series
  and rollback, grand total, e-journal chain, field encryption, upgrade from S5b, speed).
- **Decisions and deferrals**: buyer details are typed per sale (customer TIN on the customer record later); the
  "restore first" lock after data loss comes with backup/restore in Sprint 09; the BNPC weekly cap counts this
  terminal only until sync; statements of account are not journaled (not a sales document); held carts drop the
  special discount (no ID numbers in held-cart files); only one beneficiary per sale.

## How to test on the PC (task 7)

1. `git pull`, rebuild, run. Home shows **Version 0.7.0** and, under Manage, **BIR registration and SC/PWD discounts**
   and **BIR records**.
2. **Products** → open a medicine (or any test item) → switch on **SC/PWD 20 % item** → Save these settings. Open rice
   (KG) → switch on **Basic necessity** → Save.
3. **Sell** the medicine at ₱112 → **SC / PWD discount** → SC → name → OSCA ID → TIN blank. The line shows the special
   discount ₱20 + VAT ₱12, total **₱80**. Complete: the receipt shows the SC/PWD lines, the masked ID and a
   signature line; the title "Sale 0000000001 done" shows the series number.
4. Sell 60 KG of rice (₱3,000) with the same senior: 5 % is taken only on the first ₱2,500 (₱125). A second sale the
   same week gets no more BNPC discount.
5. Sell something for ₱1,000 or more: the till asks for buyer details (Skip or Enter).
6. **Today's sales** → open a sale → **Return items** → enter 1 of an item, leave "Back on the shelf" on, refund by
   Cash, reason → Take the return (manager approval) → the return slip prints; stock goes back. Try a credit sale:
   the refund can go to the customer's account.
7. Void another sale: a void slip prints with its own series number. A sale with returns can't be voided.
8. **BIR records** → Show totals (grand total only grows), e-journal Show / Export TXT / Export CSV / Check chain,
   discount register Show / Export CSV.
9. Optional, on a **test install only**: fill in every field of **BIR registration** with test values → new sales
   print the registered layout ("CASH" or "CHARGE" title and the registration footer) → **Clear registration**
   afterwards. Real details only after accreditation.

## Acceptance criteria (all must pass before Sprint 07)

- Build 0 warnings / 0 errors, all tests pass, CI green.
- A device upgraded from Sprint 05b keeps all its data; new permissions are added once.
- Invoice, void and return numbers are gap-free per terminal, never reused, assigned in the same transaction as the
  document; a failure uses no number (proven by tests).
- The grand total never decreases and equals the sum of all sales on the terminal (proven by tests).
- Every issued document is in the e-journal with an unbroken hash chain; export works.
- Special discounts follow the configured rules: VAT exemption, qualified items only, weekly cap, no double discount;
  beneficiary ID numbers are encrypted at rest.
- Without complete BIR details the app never prints "Invoice"; with them it prints the registered layout.
- Returns never change the original sale; stock and customer balances are corrected by new records.

## Open questions for the owner

Defaults are used if you approve without answering.

1. **VAT or non-VAT registered?** Default: **VAT-registered** (as in Sprint 03). Non-VAT changes the title and drops
   the VAT lines; it is a setting either way.
2. **Which special discounts at the start?** Default: **SC, PWD and the SC/PWD 5 % BNPC discount on**; Solo Parent,
   NAAC and MOV built but **off** until your tax practitioner confirms the current rules.
3. **Returns:** window **30 days**, refund in **cash or the original method**, credit sales refunded **to the
   customer's account**, always with a manager? Default: yes to all.
4. **Charge and cash sales:** one invoice series for both (default) or two series (Charge / Cash)? Ask your tax
   practitioner; it is configuration.
5. **Buyer details threshold:** ₱1,000 to VAT-registered buyers (default, per RR 7-2024 as amended), or always ask?
6. Questions for your **tax practitioner** are added to `docs/COMPLIANCE-PH.md`: the exact invoice wording and
   footer phrase, Charge/Cash titles, which of your items count as BNPC (rice, sugar, cooking oil …) and whether
   agrivet medicines qualify for the SC/PWD 20 %.
