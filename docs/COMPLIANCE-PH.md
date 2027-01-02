# UniversalPOS — Philippine regulatory requirements

Researched December 2026 from BIR, NPC and professional-firm summaries of the issuances below.
**This is an engineering checklist, not legal or tax advice.** Before the app issues invoices to real
customers, the owner validates these points with a BIR-accredited tax practitioner and the RDO, and the
software goes through BIR accreditation. Rules change; Claude must not hardcode rates, wording or
thresholds that are marked *configurable*.

## 0. Compliance gate (read first)

- Software developed by a business for its own use makes the owner a **pseudo-supplier**. Sales
  machines/software need **BIR accreditation** (currently under RMO 24-2023, through the Enhanced
  eAccReg system), and each terminal needs its own **Permit to Use (PTU)** and **Machine Identification
  Number (MIN)** before it issues invoices.
- Until a terminal's registration details (accreditation no., PTU no., MIN, machine serial) are entered
  and verified in settings, the app **must not print anything labelled "Invoice"**. Documents print with
  the header `NOT AN INVOICE — SYSTEM NOT YET REGISTERED WITH BIR`. The owner keeps using their existing
  registered invoices for real sales until then.
- After accreditation, **major enhancements require re-accreditation** (new functionality, new
  validations or reports, database platform changes, parameter-setting changes); minor ones must be
  reported to the RDO. Therefore the update system has an **accredited release** concept (see §6).

## 1. Invoices (EOPT Act RA 11976; RR 7-2024 as amended by RR 11-2024; RMC 77-2024)

- Documents are titled **"Invoice"** (or "Cash Invoice", "Charge Invoice"). Never print
  "Official Receipt" — those are no longer valid for claiming input tax.
- VAT-registered seller: issue a VAT invoice for **every** sale, whatever the amount.
  Non-VAT seller: issue a non-VAT invoice for sales of **₱500 or more** and whenever the buyer asks.
  (Threshold = configurable setting.)
- Required content (implement every item; wording configurable per tenant):
  - Seller registered name and registered address; `VAT Reg TIN 123-456-789-00000` (TIN + 5-digit branch
    code) or `Non-VAT Reg TIN …`; business style optional.
  - The word "Invoice", serial number, date (and time) of transaction.
  - Per line: quantity, unit cost/price, description.
  - VATable sales, VAT amount shown separately, VAT-exempt sales, zero-rated sales, discounts, total
    amount due (stated as VAT-inclusive). Lines that are exempt or zero-rated are labelled
    "VAT-exempt sale" / "zero-rated sale".
  - Buyer registered name, address and TIN — **required when the sale is ₱1,000 or more to a
    VAT-registered buyer** (threshold configurable); always provide the fields so a buyer can request them.
  - Footer: supplier (here: the owner as pseudo-supplier) name, address, TIN, accreditation number and
    validity dates; BIR PTU number and date; MIN; machine serial number. Any additional fixed phrase the
    BIR requires is a configurable footer line — confirm current wording with the RDO.
- Numbering: one **sequential, zero-padded series per registered terminal (MIN)**, no gaps, no
  duplicates. Voids and returns/refunds each use their **own separate series** and reference the
  original invoice number. Originals are never altered or deleted.
- **Reprints** print `REPRINT` with the reprint date/time, create no new sale, change no data, require
  permission and are logged.
- **Credit sales and collections (utang, Sprint 05b).** A sale charged to a customer's account is still a
  sale at that moment: the receipt marks "Charged to account" and the balance after the sale. A later payment on
  account gets a separate `PAY-…` payment slip, which until registration is headed `PAYMENT SLIP` plus the
  `NOT AN INVOICE` line. **Question for the tax practitioner:** under RR 7-2024, should a credit sale print a
  "Charge Invoice" (and a cash sale a "Cash Invoice") in their own series, and what document, if any, the store
  issues when it collects utang (no "Official Receipt" any more). The wording and series are configuration, so the
  answer can be applied in Sprint 06 without a redesign.
- Offline sales sync later without duplicate or skipped numbers (already guaranteed by per-terminal
  sequences). **If the local database is lost**, the terminal must not issue invoices until the last
  invoice number, grand total and Z-counter are restored from the cloud copy; it must never restart at 1.

## 2. POS machine controls (RR 11-2004; RMO 24-2023; RMO 27-2014)

- **No training mode, no-sale mode** or any mode that completes a sale without recording it, in any
  build that can be installed on a business terminal. Demo/testing uses separate dev builds on test devices.
  The Beta app (docs/BETA.md) is not a business build: it is a separate app that marks every screen and print as BETA and refuses
  BIR registration. The live app has no such mode and none of its code.
- **Non-resettable accumulated grand total** per terminal, stored durably and backed up.
- **Z-reading** (end of day, one per business day per terminal): Z-counter, reset counter, beginning and
  ending invoice numbers, previous and present accumulated grand total, gross sales, discounts by type,
  VATable sales, VAT amount, VAT-exempt sales, zero-rated sales, voids, returns/refunds, cancellations,
  net sales, payment-method breakdown. Must reconcile with the e-journal and backend reports.
- **Closed day** (Sprint 49): after the Z of a day, that counter takes no sale, void, return, payment or new shift for it. One Z covers one day.
- **Withholding tax** (RMC 112-2026): registered invoices print a "Less: Withholding Tax" line. Needed at once for POS registered from Oct 16, 2026,
  and by Mar 31, 2027 for older ones.
- **Not valid for claim of input tax**: printed on every document that isn't a VAT invoice.
- **Handwritten replacement** (RR 16-2018): on the buyer's request, recorded with the booklet's number and deducted in the sales summary.
- **Registration is protected**: after registered invoices were printed, it is cleared only with the BIR's cancellation reference, and the counter stops
  until it is registered again.
- **X-reading**: per-cashier/shift accountability report, can be printed any number of times.
- **E-journal**: a copy of every document printed (invoices, voids, refunds, reprints, X/Z readings),
  exportable in a readable format (TXT/CSV/PDF) — not only a hidden database table.
- **Audit trail** with date/time, user, activity and data values for: login/logout, sales, voids,
  cancellations, refunds/returns, price overrides, discounts, reprints, tax-classification changes,
  master-data edits, exports, settings changes, admin actions, sync and remote access.
- **Backend reports**: sales summary by tax type and transaction type; discount reports per
  beneficiary type; void/refund/cancellation report; reprint report; manual-invoice replacement report;
  all exportable.
- BIR may inspect terminals during store hours and request backend reports; the owner must be able to
  produce them from the device and from the cloud.
- Periodic sales reporting to the BIR (eSales/e-reporting) — implement as an export per machine and
  month (including zero-sales months); confirm the current submission channel with the RDO.

**Self-ordering kiosks (Sprint 19).** A kiosk, or the QR menu on a customer's phone, takes a request, not a sale: it prints nothing, uses no series and adds to no total; the registered
till issues the invoice when the cashier is paid. Our reading of RMO 24-2023 is that an ordering machine still needs registration and a Permit to
Use, without accreditation. *Question for the tax practitioner:* confirm this, and what to file for each kiosk, before live use.

## 3. Special discounts (configurable rules engine)

Implement discounts as **effective-dated, configurable rules** (rate, VAT treatment, eligible item
categories, caps, required beneficiary fields), reviewed by the owner's accountant. Defaults to seed:

| Type | Law (for reference) | Default treatment |
|---|---|---|
| Senior Citizen (SC) | RA 9994 | 20% discount + VAT exemption on qualified items |
| Person with Disability (PWD) | RA 10754 | 20% discount + VAT exemption on qualified items |
| PWD/SC basic necessities special discount | RA 10754 / JAO 17-01 | 5%, no VAT exemption, on basic necessities & prime commodities (caps configurable) |
| Solo Parent | RA 11861 | per current rules (configurable) |
| National Athletes & Coaches (NAAC) | RA 10699 | per current rules (configurable) |
| Medal of Valor (MOV) | per RR 7-2024 | per current rules (configurable) |

- **No double discount**: a person who is both SC and PWD gets only one 20% discount per transaction.
- Record per beneficiary: name, ID number (OSCA/PWD/other), TIN if given, invoice no., gross amount,
  discount, VAT exemption; print space for the beneficiary's **signature** on in-store transactions.
- The invoice shows the detailed breakdown (20% discount and 12% VAT exemption separately).
- Keep the separate discount records needed for the establishment's tax deduction claims.

### Status in the app (Sprint 06, app 0.7.0)

Built: per-terminal gap-free series for sales, voids and returns (10 digits, taken in the document's transaction);
non-resettable accumulated grand total and running totals; hash-chained e-journal of every printed document (sale,
void, return, reprint, payment slip, payment void) with TXT/CSV export and a chain check; BIR registration screen
(effective-dated; the registered layout is used only when every field is filled in, and old documents keep the
layout of their own time); SC/PWD 20 % + VAT exemption on items flagged "SC/PWD 20 %", SC/PWD 5 % on items flagged
"BNPC" up to ₱2,500 of purchases per beneficiary per Monday–Sunday week (JAO 24-02), one beneficiary per sale, ID
numbers and TINs encrypted (AES-256-GCM); discount register with CSV; buyer details asked from ₱1,000 (optional);
returns within 30 days with refund in cash, the original method or to the customer's account. Solo Parent, NAAC and
MOV are configured but off. Deferred: BNPC cap across terminals (needs sync), customer TIN on the customer record.
The offline "restore first" rule is built in Sprint 09 (docs/SPRINT-09.md): a terminal's series continues on one device
only (move file locks the old device), an older backup can't go back over issued numbers, and a restore on a
replacement device continues after the last numbers printed on paper, with the skipped range in the e-journal.

How the app computes SC/PWD on a VAT item (to confirm): price ₱112 → VAT-exclusive base ₱100 → VAT exemption ₱12 →
20 % discount ₱20 → customer pays ₱80, recorded as a VAT-exempt sale of ₱80. BNPC 5 % is taken on the price with VAT,
and VAT is computed on what the customer pays.

### Questions for the tax practitioner (added in Sprint 06)

1. On an SC/PWD sale, should the invoice show the VAT-exempt sale as the amount after the 20 % (₱80 in the example
   above) or before it (₱100)?
2. Titles: "CASH INVOICE" for cash sales and "CHARGE INVOICE" for credit sales, one series for both — correct, or
   two series?
3. May the beneficiary's full OSCA/PWD ID number print on the invoice (the app does once registered), or should it
   be masked like on the unregistered slip?
4. Which of the store's items count as basic necessities and prime commodities (rice, sugar, cooking oil …), and do
   agrivet medicines qualify for the SC/PWD 20 %?
5. The exact footer phrase and validity statement required on the registered invoice.

### Status in the app (Sprint 07, app 0.8.0)

Built: shifts per terminal with a starting cash fund and a blind closing count; cash in/out and no-sale drawer opens
recorded with slips and manager approval; X-reading per shift (and "so far"); Z-reading once per business day after
all shifts close, with a gap-free, never-reset Z-counter, previous and present grand total (present = previous + net
sales of the period), totals since the previous Z and a breakdown by payment method; reprints marked `REPRINT`; all
in the e-journal. No Z is taken on a day with no sales (the next Z covers everything since the last one).

### Questions for the tax practitioner (added in Sprint 07)

1. Must a Z-reading be produced for a business day with no sales (a zero Z), or is it enough that the next Z covers
   the period?
2. Is a Z-reading taken after midnight for the previous business day acceptable, and should it carry that day's date
   or the date it was printed?
3. Must the X-reading list cash in/out and no-sale opens, or only the sales totals?

### Status in the app (Sprint 08, app 0.9.0)

Built: backend reports on the device (sales summary by tax per day with voids and returns, special discounts by
type, voids, returns, reprints), exportable to CSV and audited; monthly sales export per terminal with one row per
day from the Z-readings (zero days included, MIN shown as `NOT REGISTERED` until registration).

### Questions for the tax practitioner (added in Sprint 08)

1. The exact column layout, file format and submission channel for the monthly sales report per machine (is our CSV
   with daily Z rows acceptable, or is a BIR template required?).
2. Must supplier purchases and expenses be kept in a BIR-format purchase book on the device, or is that part of the
   later accounting phase (books of accounts)?

### Status in the app (Sprint 08d, app 0.12.0)

Built: e-wallet cash-in/cash-out, bank transfer, load and bills payments recorded as services. The principal is the
customer's money passing through: it is drawer cash (`ServiceIn`/`ServiceOut`) and a store-wallet ledger line,
**never** a sale, never in the grand total or VAT. The store's fee is sold as the built-in "Service fee" item (VATable
by default) on its own sales document, so it is in the series, grand total and Z-reading. Load commissions are
reported as services income only. X/Z-readings print "Services cash in/out" lines so the cash count balances.

### Questions for the tax practitioner (added in Sprint 08d)

1. Is selling the service fee as a VATable "Service fee" item on the sales series right, or should fees be
   VAT-exempt or kept off the sales series as other income?
2. How should load/e-wallet commissions (dealer discounts) be reported: as income when earned, and on which document?
3. Does acting as a payment centre (bills, cash-in/out) need any BIR or BSP registration (e.g. as a cash agent of the
   e-wallet) or a separate document for the customer beyond our "service acknowledgement" slip?

### Food service (planned in Sprint 08e)

Restaurants and carinderias: SC (RA 9994) and PWD (RA 10754) get 20 % + VAT exemption on food for their exclusive
consumption; group meals by pro-rata share or picked items (setting); take-out/delivery limited to one single-serving
meal with drink (RMC 71-2022, setting); service charge (RA 11360) shown as its own line and 100 % distributable to
covered staff; bills, order slips and kitchen tickets print "THIS DOCUMENT IS NOT VALID FOR CLAIM OF INPUT TAX".

### Questions for the tax practitioner (added in Sprint 08e)

1. Is a service charge part of VATable sales when it is fully distributed to staff (RA 11360), and is it computed
   before or after the SC/PWD discount? Does the SC/PWD diner's share of the service charge get any discount?
2. For group dining, is pro-rata (bill ÷ diners × SC/PWD diners) acceptable to the BIR, or must the restaurant
   identify the items each beneficiary ate?
3. Does the RMC 71-2022 single-meal cap also apply to walk-in take-out, or only to phone/online/delivery orders?
4. Are order type (dine-in/take-out), table and service charge lines on the invoice a "minor" change for an
   accredited POS?

### Status in the app (Sprint 08e Step 3, app 0.19.0)

Built as settings, defaults pending the practitioner: service charge as a VATable line (SVCCHG product; its tax category
can be changed), computed before the SC/PWD discount on VAT-inclusive amounts, no discount on it; group SC/PWD by
pro-rata (beneficiaries ÷ diners of each qualified item, VAT removed then 20 %) or ticked items, one register row per
beneficiary; take-out/delivery items ticked, at most 3 per beneficiary; bills print "BILL - NOT AN INVOICE" and the
input-tax note with no series number; cash tips are drawer lines, not sales. One SC/PWD type per bill.

### Questions for the tax practitioner (added in Sprint 08e Step 3)

1. Is the service charge worked out on VAT-inclusive menu prices, or on the VAT-exclusive amount?
2. Is "split equally" as one invoice with several payments acceptable, or must each payer get their own invoice?
3. May a senior and a PWD share one bill (one invoice with both discounts), or should they be separate invoices?
4. Is the take-out limit better expressed as items per beneficiary (our setting) or as a peso amount?
5. Are cash tips recorded only in the drawer (not sales) correct when they are passed in full to staff?

### Status in the app (Sprint 08e Step 4, app 0.20.0)

Delivery-app orders are typed in by hand and sold at the channel's own prices (a normal invoice at the price the
customer pays, with a "Channel" line and the app's order number); the commission is kept on the sale for reports only and
does not change the invoice, VAT or grand total. X/Z-readings add an order-type block (amounts of completed sales, no
voids) with delivery channels, commission, guests and service charge. A "service charge to distribute" report supports
RA 11360 (all service charges to covered employees, at least every two weeks).

### Questions for the tax practitioner (added in Sprint 08e Step 4)

1. For GrabFood/foodpanda orders, who issues the invoice to the customer: the store (at the app price, as built) or the
   platform? Is the platform's commission an expense of the store supported by the platform's own invoice?
2. When the platform pays the store net of commission, is recording the sale at the full app price with the commission
   as a separate expense correct?
3. Is the order-type/channel block on the X- and Z-readings acceptable as a minor change?
4. Is the service charge distributed under RA 11360 treated as part of gross sales for VAT (it is VATable by default)?

### Questions for the tax practitioner (added in Sprint 09)

1. After a device is lost and restored from a backup older than its last sale, the app continues the series after the
   last invoice and Z-reading numbers the owner reads from paper, and records "numbers skipped after restore" in the
   e-journal. The sales between the backup and the loss are not in the e-journal or grand total. Is this acceptable, and
   must the RDO be notified (and how)?
2. When a terminal's data moves to a replacement device (same MIN/PTU, same series), does the replacement need a new
   PTU or a notice to the RDO? (Hardware serial number changes.)

## 4. Electronic invoicing (EIS) — design-ready, not yet built

- RR 11-2025 as amended by RR 26-2025, RMC 98-2026 and RMC 123-2026: covered taxpayers (online sellers of ₱3M and more a year, large
  taxpayers) must issue e-invoices by **30 April 2027** (was 31 December 2026); micro taxpayers are exempt; mandatory sales-data transmission to the BIR EIS
  starts only when the BIR issues further rules. POS users become subject when the BIR issues separate
  implementing rules.
- Action now: keep invoice data fully structured (seller, buyer, lines, tax breakdown, totals,
  references) so it maps to the BIR EIS JSON format later, and leave room for a digital signature and a
  "Permit to Issue e-invoice" setting. Re-check coverage before each release.

## 5. Record retention (NIRC Sec. 235 as amended by RA 11976)

- Books and accounting records: **at least 5 years** from the day after the return-filing deadline.
  UniversalPOS keeps invoices, e-journals, Z/X readings, audit trails and backend reports for a
  configurable period, **default 10 years** (the earlier BIR rule, still cited for POS records) — safe in
  both readings.
- Data needed for tax records is excluded from privacy erasure requests until the retention period ends
  (legal-obligation basis), then disposed of securely.
- The owner keeps access and a full export even if a future SaaS subscription ends.

## 6. Releases vs accreditation

- Every release has a version, changelog, and a flag `bir_accredited_version`. The **stable** update
  channel for business terminals only serves accredited builds (or builds whose changes the owner has
  classified as minor and reported). Claude labels each change it makes as *minor* or *major* in the
  changelog so the owner can decide.

## 7. Data Privacy Act of 2012 (RA 10173, IRR, NPC circulars)

Personal data in this system: customers (name, phone, email, address, TIN), SC/PWD/solo-parent
beneficiaries (ID numbers; PWD status reveals disability = **sensitive personal information**),
employees (government ID numbers — TIN, SSS, PhilHealth, Pag-IBIG — salary, bank details,
attendance), users and audit logs.

- **Data minimisation**: collect only what a feature needs. Customer records are optional for sales.
- **Lawful basis** recorded per data category (legal obligation for tax/discount records, contract for
  employees, consent for marketing — no marketing features without explicit opt-in).
- **Security measures** per NPC Circular 2023-06 (organisational, physical, technical) — see
  `docs/SECURITY.md`. Sensitive fields are encrypted at field level in addition to database encryption.
- **Privacy notice** screen/printout template and a configurable notice URL on invoices.
- **Data subject rights**: export a person's data, correct it, and erase or anonymise it where no legal
  retention applies.
- **Breach management** (NPC Circular 16-03): notify the NPC and affected data subjects **within 72 hours**
  of knowledge or reasonable belief of a notifiable breach. The system supports this with security-event
  logging, alerts and a breach-report data export; `docs/SECURITY.md` has the runbook.
- **DPO and registration** (NPC Circular 2022-04): the owner designates a Data Protection Officer;
  registration with the NPC is mandatory above certain thresholds (e.g. 250+ employees, or large-scale
  processing of sensitive personal information) — the owner checks the criteria. When UniversalPOS is
  offered as SaaS, the owner becomes a **personal information processor** for each tenant and needs a
  data processing agreement with them.

## 8. Payroll and labour rules (Phase 9)

- SSS, PhilHealth and Pag-IBIG contribution tables, BIR withholding-tax tables, 13th-month pay,
  minimum wages per region, holiday/overtime/night-differential premiums: all **versioned,
  effective-dated configuration** loaded by an admin, never constants in code.
- Each payroll run stores the rule versions and inputs used, so approved payroll never changes when
  rates change. Payroll output must be reviewed by the owner's accountant before first use.

## Sources consulted

BIR RR 11-2004, RR 7-2024, RR 11-2024, RMC 77-2024, RMO 24-2023, RMC 72-2025, RR 11-2025, RR 26-2025,
RMC 98-2026; RA 11976 (EOPT); RA 9994; RA 10754; NPC Circulars 16-03, 2022-04, 2023-06 — via BIR, NPC,
Supreme Court E-Library, PwC, KPMG, Grant Thornton, Forvis Mazars, Baker McKenzie and Respicio & Co.
summaries.

### Status in the app (Sprint 10 Step 3c, app 0.22.0)

A replacement counter can continue a broken, lost or retired counter's invoice, void and return series, Z-counter and
grand total from the cloud (Settings › Sync › *Continue an old counter's numbers*). The old counter must be blocked first,
each old counter is continued once, and only by a counter that has issued nothing. The cloud knows the numbers up to the
old counter's last upload; the replacement's e-journal records where each series continues and that later numbers are
not known. The BIR registration (accreditation, PTU, MIN) is **not** carried over: it belongs to the machine, so the new
counter prints `NOT AN INVOICE` until its own is entered.

### Questions for the tax practitioner (added in Sprint 10 Step 3c)

1. When a POS machine breaks and is replaced, should the replacement continue the old machine's series, Z-counter and
   grand total (as built), or start its own after the new PTU, with the old machine's last numbers reported to the RDO?
2. If the old machine issued numbers after its last upload that can't be recovered, what does the RDO need (the e-journal
   note, a sworn statement, a report of the last known number)?
3. Is continuing on a replacement a minor or a major change?

### Questions for the tax practitioner (added in Sprint 13)

- Goods moving between branches of the same business: may the POS transfer slip travel with them, or is a BIR-registered delivery receipt or
  transfer document needed? Until answered, the slip says it is not a sale and the owner keeps using any registered document they have.
- Goods still on the way on December 31: in which branch's year-end inventory list do they belong? The app counts them in neither store and
  shows their value separately.
- Stores under different TINs: moving goods between them is likely a sale. The app only allows transfers inside one business account.

### Computers and gadgets (Sprint 14)

Built in: one price per product, no surcharge for cards or installments (DTI); a claim is accepted with the receipt **or** the warranty card and is
marked after 30 days (Consumer Act, RA 7394); no slip says "No return, no exchange". Deposit, quotation and service slips say they are not a sale
and have their own numbers, outside the sales series.

### Questions for the tax practitioner (added in Sprint 14)

- Deposits on reservations and pre-orders: is VAT due and a sales document needed when the deposit is received, or at pick-up (as built)? What does
  a deposit count as when the store keeps it after a cancellation?
- A unit given free under warranty: which document should go with it? The app prints a service slip and records a stock movement at cost, no sale.
- Is this module a minor or a major change for an accredited version?

### Questions for the tax practitioner (added in Sprint 30)

- A POS machine moves from one branch to another branch of the same business. The app closes the old counter (series, Z-counter and grand total stay with
  the old branch) and starts a new counter with new numbers, which prints `NOT AN INVOICE` until its own PTU and MIN are entered. Is that right, and what
  must be filed with the RDOs of the old and the new branch?
- Is this a minor or a major change for an accredited version?

### Questions for the tax practitioner (added in Sprint 49)

- Annex E-1: the app counts "VAT payable" as output VAT less the VAT of returns, voids and handwritten replacements, and "Net sales" as sales with VAT included, after
  discounts, returns, voids and replacements. Is that the reading the BIR uses?
- The withholding tax line always prints 0.00, because the counter takes nothing off. Is that enough, or must the cashier enter the amount?
- Is the business day allowed to follow the day a shift was opened, for a store that closes after midnight?
- A handwritten replacement is dated from the day of the sale until the day it is recorded. Is a later date than the sale acceptable?

### Questions for the tax practitioner (added in Sprint 50)

- SC/PWD discounts on an item sold at a promo or quantity price: the app takes the 20% (or 5%) off the promo price, as it already did for quantity prices. Should it instead
  give the higher of the two, the promo or the SC/PWD discount on the normal price?
