# UniversalPOS — Database blueprint

Blueprint for EF Core entities and migrations. Build tables when their phase starts; Sprint 01 needs only
the ones marked **S1**. Naming: `snake_case` tables/columns (use `EFCore.NamingConventions` on PostgreSQL
or explicit configuration), UUID keys, `numeric(19,4)` money, UTC `timestamptz`.

PostgreSQL schemas: `platform`, `identity`, `organization`, `catalog`, `pricing`, `sales`, `inventory`,
`purchasing`, `customers`, `cash`, `accounting`, `expenses`, `payroll`, `sync`, `audit`.
SQLite has no schemas; use the same table names without prefix.

## Common columns

All synced business rows: `id uuid`, `tenant_id`, (`branch_id` where store-owned), `created_at`,
`created_by`, `updated_at`, `row_version` (master data), `sync_status` (device only).
Tenant safety on PostgreSQL: composite unique `(tenant_id, id)` on parents and composite FKs
`(tenant_id, x_id)` on children, so a row can never point at another tenant's data. Row-Level Security
is added in Phase 11 as defence in depth.

## Tables by module

**Platform & organization** — `tenants` **S1** (code, name, status) · `business_profiles` **S1**
(legal_name, trade_name, business_type, currency_code default PHP, timezone default Asia/Manila — config,
not hardcoded) · `branches` **S1** (code, name, address, timezone, status; unique tenant+code) ·
`warehouses` · `terminals` (branch_id, device_id, terminal_code) · `business_settings` ·
`subscription_plans`, `subscriptions` (SaaS, Phase 11).

**Identity & devices** — `users` **S2** (username, display_name, password_hash, pin_hash, status,
failed_attempts, locked_at, last_sign_in_at) · `roles` **S2** · permissions are a fixed catalogue in code (keys
stored in `role_permissions` **S2**) · `user_roles` **S2** (role_id, branch_id nullable = all the user's stores) ·
`user_branches` **S2** · `business_settings` **S2** (versioned JSON, e.g. security settings) · `devices` **S1** (branch_id,
device_name, platform, app_version, last_seen_at) · cloud only, schema `identity` **S2**: `activation_codes`
(code_hash, kind, expires_at, used_at), `device_credentials` (public_key, status, revoked_at),
`device_refresh_tokens` (token_hash, family_id, used_at), `device_nonces` ·
`audit_logs` (user, branch, action, entity_type, entity_id, old_values, new_values).

**Catalog & pricing** — `categories` **S3** (parent_id, depth ≤ 3) · `brands` **S3** · `units` **S3** (code,
decimal_places 0–3) · `products` **S3** (sku unique per tenant, name, receipt_name ≤ 32, type, base_unit_id,
tax_category_id, category_id, brand_id, allow_price_override, is_active, search_key) · `product_units` **S3**
(pack sizes: unit_id, quantity_in_base) · `product_barcodes` **S3** (code, unit_id; unique — the device database
holds one business, PostgreSQL will use tenant+code) · `price_lists` **S3** (branch_id null = all stores) ·
`product_prices` **S3** (append-only: list, product, unit, amount — null on a store list = back to the default —
effective_from, created_at, created_by) · `tax_categories` **S3** (VAT, VAT-EXEMPT, ZERO-RATED) · `tax_rates` **S3**
(rate as scaled integer, effective_from) · tax settings live in `business_settings` (key `tax`) **S3**.
Later: `product_variants` (variant_sku, attributes_json) if the owner needs variants (Sprint 03 question 1).

**Sales** — `sales` **S5** (branch, device, user, number per device e.g. `SAL-1A2B3C4D-000123` from
`document_sequences` — not the BIR series, which comes in Sprint 06 —, status Completed→Voided, price_mode
Auto/WholesaleAll, customer_name text, gross, line_discounts, sale_discount, total, vatable_sales, vat_amount,
vat_exempt_sales, zero_rated_sales, tendered, change, approved_by, void_id, occurred_at; index branch+occurred_at,
unique number) + `sale_lines` **S5** (snapshots: product, sku, receipt name, unit and unit code, quantity,
quantity_in_base, unit_price, list_price, price_source Retail/Break/WholesaleAll/Override, tax category, tax kind and
rate, gross, line_discount, sale_discount_share, net, vat_amount, unit_cost and cost_amount for COGS) +
`sale_payments` **S5** (method code and name, amount applied, tendered, change, reference) · `sale_voids` **S5**
(number `VOD-…`, sale, sale number, reason, approved_by; unique per sale; the sale's stock comes back as reversing
`Sale` movements) · `held_carts` **S5** (device-local drafts: label, cart JSON, user; never synced) ·
`product_price_breaks` **S5** (`bundle_total` **S50**: what `min_quantity` costs together, then `price` is null; `sale_lines.bundle_size` **S50**; docs/SPRINT-50.md; append-only like prices: list, product, unit, min_quantity, price — null removes the
break — effective_from) · `products.image_file` **S5** (photo file name in the app data folder) · sales settings
(payment methods, discount limit, receipt footer) live in `business_settings` (key `sales`) **S5**.
**S6** additions: `sales.invoice_number` (BIR series, unique per device), `special_discount_type`, `beneficiary_id`,
`beneficiary_name`, `buyer_name`, `buyer_address`, `buyer_tin_encrypted`, `special_discounts`, `vat_exemptions`;
`sale_lines.special_kind` (Qualified / Bnpc), `special_discount`, `vat_exemption`, `returnable`;
`sale_voids.series_number` (void series, unique per device); `sale_returns` **S6** (`RET-…` number, series_number,
sale, refund method code and name, reason, totals, approved_by) + `sale_return_lines` **S6** (sale line number,
quantity, restock, gross, net, vat, cost). Refunds to a customer account are `ChargeReversal` lines in
`customer_transactions`. Later: `receipt_templates`.

**Inventory** — `stock_movements` **S4** (append-only source of truth: branch, product, type, quantity_delta in base
units, unit and quantity as entered, unit_cost, cost_amount, document_id, reason, reversal_of_id, user, device,
approved_by, occurred_at) · `stock_balances` **S4** (projection updated in the same transaction: on_hand,
average_cost, value, movement_count, reorder_level; unique branch+product) · `stock_documents` **S4** (opening,
delivery, adjustment, conversion, count; Draft→Posted→Reversed; number per device e.g. `DLV-1A2B3C4D-000012`
from `document_sequences`; supplier text, reference, reason, notes, blind count, category scope,
reversal_of_id) + `stock_document_lines` **S4** (product, unit, quantity, quantity_in_base, unit_cost,
direction, expected and counted for counts) · `cost_lots` **S4** (one per delivered or opening line: quantity,
unit cost per base unit, supplier, received_at, is_reversed; for FIFO reports later) · `stock_transfers`
(source_branch_id, destination_branch_id, status Draft→Dispatched→Received) + items (Phase 7).

**Purchasing** — `suppliers` · `purchase_orders` + items · `goods_receipts` + items ·
`purchase_invoices` · `purchase_returns`.

**Customers & cash** — `customers` **S5b** (code unique per tenant e.g. `C0001`, name, phone, address, notes,
credit_limit, terms_days, status Active/Blocked/Inactive; versioned master data; no ID numbers) ·
`customer_addresses` · `customer_accounts` **S5b** (per customer and store: balance — negative = advance —,
last charge/payment, transaction_count; projection updated in the same transaction as the ledger line) ·
`customer_transactions` **S5b** (append-only ledger: type Charge / Payment / ChargeReversal / PaymentReversal /
Adjustment, signed amount, balance_after, reference type/id/number, reason, reversal_of_id, due_date, approved_by,
occurred_at) · `customer_payments` **S5b** (`PAY-…` number per device, method, amount, tendered, change, reference,
remarks, status) · `customer_payment_voids` **S5b** (`PVD-…`, payment, reason, approved_by) · `sales.customer_id`
**S5b** (the sale's customer; `customer_name` stays as the snapshot) · `cash_sessions` (terminal, cashier, opening/closing amount, status) ·
`cash_movements` · `cash_reconciliations` (per payment type: expected, actual, variance).

**Accounting** — `chart_of_accounts` · `accounting_periods` · `journal_entries` (source_type,
source_id, status) · `journal_lines` (debit, credit) — posted entries must balance (Σdebit = Σcredit),
enforced in Domain and by a DB check/trigger on PostgreSQL; posted = immutable · `bank_accounts` ·
`bank_transactions` · `bank_reconciliations`.

**Expenses** — `expense_categories` (account_id) · `expenses` · `expense_attachments` ·
`expense_approvals` (multi-level, limits) · `expense_payments`.

**Payroll** — `employees` · `employee_branches` · `employee_positions` · `employee_contracts` ·
`attendance_records` · `leave_types` · `leave_requests` · `payroll_periods` · `payroll_runs` ·
`payroll_items` · `payroll_item_details` · `payroll_adjustments` · `payslips`. Statutory rules
(BIR, SSS, PhilHealth, Pag-IBIG) are versioned, effective-dated configuration, never hardcoded; each run
stores the rule version and inputs used.

**BIR compliance as built in Sprint 06 (SQLite)** — `terminal_registrations` **S6** (append-only, effective-dated BIR
details per device; a cleared row turns the registered layout off) · `document_series` **S6** (device, type
Invoice/Void/Return, last number; unique device+type, row-version concurrency; numbers are taken inside the
document's transaction) · `terminal_totals` **S6** (append-only increments per document) + `terminal_total_balances`
**S6** (projection: grand total = accumulated net sales, gross, regular and special discounts, VAT exemptions, vatable,
VAT, exempt, zero-rated, voids, returns and counters) · `ejournal_entries` **S6** (device, sequence, document type and
number, exact text, occurred_at, previous hash, SHA-256 hash) · `discount_beneficiaries` **S6** (type, name,
`id_number_encrypted` and `tin_encrypted` (AES-256-GCM), `id_lookup` (HMAC for search), last 4, customer) · product
flags `products.sc_pwd_qualified`, `bnpc`, `returnable` **S6** · discount rules in `business_settings` (key
`discounts`) **S6**. Not yet: customer TIN/registered address (buyer details are typed per sale), z-readings (S07).

**Cash and readings as built in Sprint 07 (SQLite)** — `cash_sessions` **S7** (device, number, opened by/at, starting
fund, status, closed by/at, expected, counted, over/short, reason, approved by, z_reading_id; one open per device via
a filtered unique index on device + status) + `cash_count_lines` **S7** (denomination,
quantity, amount) · `cash_movements` **S7** (append-only; session, kind, reason, signed amount, is_cash, payment
method code and name, document id and number, note, user, approved by) · `readings` **S7** (X or Z, number, z_counter unique per
device, session, business date, period, from/to totals sequence, previous and present grand total, gross, net,
totals JSON, exact text) · `terminal_totals.sequence` **S7** (per device, backfilled in order) · cash settings in
`business_settings` (key `cash`) **S7**.

**Suppliers, purchases and expenses as built in Sprint 08 (SQLite)** — `suppliers` **S8** (code unique, name, contact,
phone, address, `tin_protected` (AES-256-GCM), terms days, notes, status) · `supplier_accounts` **S8** (balance, last
activity) + `supplier_transactions` **S8** (append-only; kind delivery/payment/adjustment/reversal, number, signed
amount, balance after, method, from drawer, cash movement id, stock document id, reverses id, user, approved by) ·
`purchase_orders` **S8** (number, supplier, status, expected date, note, ordered/received/cancelled at) +
`purchase_order_lines` **S8** (product, unit, quantity, expected cost, received quantity) · `expenses` **S8** (number,
category, amount, method, from drawer, `cash_movement_id` unique when set, supplier, note, voided at/by/reason) ·
`stock_documents.supplier_id`, `purchase_order_id` **S8** · `sales.cost_total` **S8** (sum of line costs, backfilled) ·
expense categories in `business_settings` (key `expenses`) **S8**.

**Sprint 08b (SQLite)** — `sales.discount_recipient_name`, `discount_recipient_id_encrypted` (AES-256-GCM),
`discount_recipient_id_last4` **S8b** (optional record of who got a cashier/manager discount; never printed) ·
built-in brands, categories and units seeded with fixed ids (`SeedIds`) once per `catalog.builtin_lists_version`
(app setting) **S8b**.

**Sprint 08d (SQLite, migration `S8d_EServices`)** — `service_transactions` **S8d** (number `SVC-…`, kind,
provider code/name snapshot, wallet, `account_protected` AES-256-GCM + `account_last4`, customer name, amount
(principal, never a sale), fee, fee_deducted, commission, reference, `fee_sale_id` → the "Service fee" sale, status,
voided at/by/reason) · `service_wallets` **S8d** (store float per branch and wallet code; balance projection,
entry_count) · `service_wallet_ledger` **S8d** (append-only, signed amount, `balance_after`, type, reference, reason)
· `cash_movements.kind` gains `ServiceIn`/`ServiceOut`, reason `ServiceFloat` (text enums, no schema change) ·
wallets, providers, fee table and load commissions in `business_settings` (key `services`, versioned and
effective-dated) **S8d** · built-in product `SVCFEE` "Service fee" (seed id, ₱0 price, price set per sale).

**Sprint 08e step 1 (SQLite, migration `S8e_FoodService`)** — `sales.order_type` **S8e** (text `None`/`DineIn`/
`TakeOut`/`Delivery`, default `None`) · `sale_lines.note` (max 100, kitchen note such as "walang sibuyas") and
`sale_lines.parent_line_number` (an add-on or set-meal part points at its item's line) **S8e** · `menu_availability`
**S8e** (branch, product, available, changed at/by, row version; unique branch + product; no row = available; not a
stock movement) · products gain type `Menu` (no stock count, SC/PWD qualified by default) · food settings (on/off,
default order type, take-out container product, add-on groups with choices, min/max picks, items and categories)
in `business_settings` (key `food`, versioned) **S8e** · built-in units ORDER, HALF, PLATE, BOWL, GLASS.

**Sprint 08e step 2 (SQLite, migration `S8e2_OpenOrders`)** — `open_orders` **S8e2** (tenant, branch, device, number
per device and day, optional name max 40, order_type, guest_count, opened/updated by and at, status
`Open`/`Paid`/`Cancelled`/`Merged`, sale_id (unique when set), closed at/by, close_reason, `lines_json` = the order's
items with sent time, ticket number and cancelled quantity, row version; a working document until paid) ·
`kitchen_tickets` **S8e2** (append-only: tenant, branch, device, user, order, number per device and day, kind
`Order`/`Cancel`, station id and name, `lines_json` snapshot, reason and approver for cancels, created at) · food
settings gain `kitchenTickets` and `stations` (name + categories). Station printers are device Preferences, not data.

**Sprint 08e step 3 (SQLite, migration `S8e3_BillSplitGroups`)** — `sale_beneficiaries` **S8e3** (owned by the sale:
sale_id + position, beneficiary_id, name snapshot, gross, special_discount, vat_exemption, net; one row per beneficiary of
a group SC/PWD bill, written with the sale) · `sales.special_split` (`None`/`ProRata`/`PickItems`) and
`sales.special_diners` · `sale_lines.special_share` (part of the line that got the special discount, 1 = all; existing
rows default to 1) · open orders' `lines_json` gains paid quantities, the split bills paid and bill print count (no
column change) · food settings gain service charge %, order types, before/after SC/PWD, the SVCCHG product id, tips,
take-out items per beneficiary and the default group method · `cash_movements.reason` gains `Tip`.

**Sprint 08e step 4 (SQLite, migration `S8e4_DeliveryFoodReports`)** — `menu_availability_changes` **S8e4** (append-only:
tenant, branch, product, available, changed_at, changed_by; one row per Today's menu tick; index branch + changed_at)
· `sales.channel_id`, `channel_name` (snapshot), `channel_order_id` (the app's order number), `channel_commission_percent`
(scaled) and `channel_commission` (money, of the total), `guest_count` (from the open order, first bill only),
`server_user_id` (who opened the order) · index `kitchen_tickets` (branch_id, created_at) for the cancels report ·
food settings gain the delivery channels (name, commission %, markup %, round-to, payment method code, own item prices,
on/off) · open orders' `lines_json` gains the channel id and order number (no column change) · `sale_lines.price_source`
gains `Channel`.

**Sprint 08e Carinderia till (SQLite, migration `S8e5_TillTypeIndex`)** — index `products (tenant_id, type, category_id)`
for the Carinderia till (menu items only) and the till category chips. No new tables: the Sell and Carinderia tills
share `products` and `sales` (one invoice series, grand total and X/Z per terminal).

**Sprint 10 Step 1 upload (SQLite, migration `S10_SyncPush`)** — `sync_outbox.next_attempt_at` (back-off: the
upload waits until then after a failure; order is kept, so a waiting row holds back the rows behind it). App settings
`sync.last_success_at`, `sync.last_attempt_at`, `sync.last_error`, `sync.warn_after_hours`.
**Sprint 10 Step 1 cloud (PostgreSQL, migration `S10_SyncProcessing`)** — schema `reporting`; `sync.sync_inbox` gains
`branch_id` (from the device token, like `tenant_id`); `reporting.sales` (id = the device's sale UUID, tenant, branch,
device, number, occurred_at, totals as `numeric(19,4)`, `voided_at`), filled by the inbox processor with
`INSERT … ON CONFLICT (id) DO NOTHING`. Events whose payload names another account or store are **parked** with the
reason, never applied.

**Sprint 10 Step 2 part B (PostgreSQL, migration `S10_PortalReports`)** — `reporting.sales` gains special_discounts,
vat_exemptions, vatable_sales, vat_exempt_sales, zero_rated_sales, cost_total, customer_id, channel_name,
channel_commission, guest_count. New `reporting` tables, each with `tenant_id` (and `branch_id` where store-owned):
`sale_payments` (sale_id + line_number), `sale_returns`, `stock_movements` (signed, base unit), `stock_levels`
(tenant + branch + product, reorder level, row_version), `products`, `units`, `categories`, `customers`, `suppliers`
(master data: display fields only, highest row_version wins), `customer_ledger` and `supplier_ledger` (signed lines),
`services` and `expenses` (set-once `voided_at`), `z_readings`. All written idempotently by the inbox processor; the
migration requeues already-processed events of these types so earlier uploads are filed.

**Sprint 10 Step 3a (PostgreSQL, migration `S10_MasterPull`)** — sequence `sync.master_seq`; `sync.master_records`
(PK tenant_id + kind + id; parent_id = product for prices; row_version; payload jsonb in the devices' shape; seq unique per
tenant; origin device/portal with device or user id), `sync.master_conflicts` (append-only: device id and version, the
server's winning version, the device's payload), `sync.master_filed_events` (inbox ids already filed). Device (SQLite):
app settings `sync.pull_cursor` and `sync.pull_problems`; no schema change.

**Sprint 10 Step 3c (PostgreSQL, migration `S10_TerminalRestore`)** — `sync.terminal_states` (device_id PK, tenant, branch,
snapshot_no, state jsonb: last number per series and accumulated totals, received_at; newest snapshot wins) and
`sync.counter_continuations` (from_device_id PK, to_device_id unique, tenant, at). Device (SQLite): app settings
`sync.terminal_state_sent` and `terminal.continued_from`; no schema change.

**Sprint 10 Step 3b (PostgreSQL, migration `S10_MasterPeople`)** — `sync.master_aliases` (tenant_id, kind, alias_id →
canonical_id): another device's id of a system role the server already keeps. Master kinds now also customer, supplier,
branch, role and user (no PIN or password hashes). Device (SQLite): app settings `sync.role_aliases` and `sync.pin_resets`;
no schema change.

**Sprint 10 Step 2 portal (PostgreSQL, migration `S10_PortalUsers`, context `PortalIdentityDbContext`)** — schema
`portal` with its own migration history: ASP.NET Core Identity tables (`AspNetUsers` with `tenant_id`, `display_name`,
`must_finish_setup`, `created_at`; tokens hold the authenticator secret encrypted) and `audit_log` (id, tenant_id,
user_id, action, detail, at, prev_hash, hash; append-only, SHA-256 chain).

**Sprint 11 Step 1 separation (PostgreSQL, migrations `S11_AccountSeparation`, `S11_PortalSeparation`)** — no new tables.
Every table with business data has `FORCE ROW LEVEL SECURITY` and the policy `own_account` (`tenant_id =
platform.current_tenant()`, i.e. the connection setting `tm.tenant_id`; unset = no rows). `sync_inbox.tenant_id` is
filled for old rows. Lookups that must cross accounts are narrow functions: `identity.tenant_of_device`,
`platform.business_clash`, `sync.tenants_with_pending`, `portal.append_audit`. Logins and rights:
`deployment/cloud/db-roles.sql`. A new table needs a policy, or `AccountSeparationTests` fails.

**Sprint 11 Step 2 plans (PostgreSQL, migration `S11_PlansAndAccounts`)** — `platform.plans` (code, name, max_stores,
max_devices, features, duration_days, grace_days, is_trial; null = no limit) · `platform.accounts` (plan_code, status, tenant_id
once the first device is linked, owner_email unique, started_at, ends_at, end_notice_for) · `platform.trial_devices`
(hardware_hash, account_id; no login can read it) · `identity.activation_codes.account_id`. The API and portal only read accounts;
`platform.start_account` joins an account and its first business, `tm_support` changes the rest. An owner without a business yet is
known by the connection setting `tm.account_id`. On the device: settings `cloud.licence`, `cloud.licence_seen_at`; no migration.

**Sprint 11 Step 3 sign-up (PostgreSQL, migrations `S11_SignUp`, `S11_PortalSignUp`)** — `portal.sign_ups` (email, password hash, code
hash, wrong_codes, terms_version; gone when confirmed or after 24 h) · `portal.sign_up_mails` (email, at; for the limits, 24 h) ·
`AspNetUsers` gains `account_id`, `must_choose_password`, `terms_version`, `terms_accepted_at`, and `tenant_id` may be null until the first
device is linked. Functions for the portal login: `platform.open_trial`, `platform.take_end_notices`.

**Sprint 12 modules (PostgreSQL, migration `S12_Modules`)** — `platform.account_modules` (account, module, on/off, optional end date) and
`platform.store_modules` (tenant, branch, module, on/off), both with row-level security. They reach a device inside its signed licence.
On the device the store's own answer is business setting `modules`.

**Sprint 12 fast food (SQLite, migration `S12_FastFood`)** — `sales.order_code` ("A27", not the invoice series), `sale_lines.meal_name`
(snapshot) · `open_orders.order_code`, `kitchen_status`, `ready_at`, `claimed_at`, `late_minutes`: a fast order is an open order that is
already paid, written with its sale and kitchen tickets in one transaction · `recipes` (tenant, product, unit, lines as JSON,
row_version; unit = the item's base unit for all sizes, or one size) · stock movement type `Ingredient`, tied to the sale · business
setting `fastfood` (menu board, meals, late minutes, ticket switch), app setting `order.letter`. A size is a unit of a menu item that
holds one serving. New events `food.open_order.kitchen`, `food.recipe.saved`, `settings.fastfood.updated`, `settings.modules.updated`.

**Sprint 13 stock transfers (SQLite, migration `S13_StockTransfers`)** — `stock_transfers` (from and to store with name snapshots, sending
device, status, problem, TRF number, who sent and approved), `stock_transfer_lines` (product and unit snapshots, quantity in base units,
unit cost, received / put back / lost), `stock_transfer_entries` and `_entry_lines` (append-only: receipt, receipt taken back, put back, loss,
cancellation; status and totals are always worked out from these). Stock movement types `TransferOut`, `TransferIn`, `TransferBack`, tied to
the transfer. Events `inventory.transfer.sent` and `inventory.transfer.entry`; app setting `sync.transfer_cursor`.

**Sprint 13 (PostgreSQL, migration `S13_StockTransfers`)** — `sync.transfer_events` (PK tenant_id + id; seq identity, transfer, from and to
store, kind, entry type, device, payload jsonb): append-only log each store downloads its own part of; row-level security. Stores added on a
device now also become `organization.branches` rows, within the plan's store limit.

**Sprint 14 computers and gadgets (SQLite, migration `S14_Gadgets`)** — `serial_units` + `serial_entries` (one row per unit with where it is now;
entries append-only) · `job_orders` + `job_order_entries` (claims and repairs) · `quotations` (also packages; lines as JSON, newest version wins) ·
`reservations` + `reservation_entries` (deposits, refunds, pick-up) · `installments` + `installment_entries` (what a lender owes) · columns:
products `serial_tracking`, `specs` and warranty terms, categories warranty terms, sale lines `serials`, warranty dates and salesperson, stock document,
transfer and return lines `serials`. Stock movement types `WarrantyOut`, `WarrantyIn`. Business setting `gadgets`. Status and balances are always
worked out from the entries.

**Sprint 15 (SQLite, migration `S15_ProductAreas`)** — `products.areas` (integer flags: 1 store, 2 carinderia, 4 fast food, 8 gadgets; never 0) says
which businesses list the product. The migration sets it from the product type, serial tracking and recipes. PostgreSQL has no change: `areas` is a
field of the product payload (docs/SPRINT-15.md §4).

**Sprint 14 (PostgreSQL, migration `S14_Gadgets`)** — `sync.store_events` (append-only log each device of a store downloads), `serial_entries` and
`sale_salespeople` for the portal's serial search and reports; row-level security on all three.

**Sprint 15 cloud (PostgreSQL, migration `S15_BusinessReports`)** — `reporting.sales` gains order_code (fast food orders only). New
`reporting.sale_lines` and `reporting.sale_return_lines` (product, name snapshot, base quantity, net, VAT, cost; row-level security) for the
portal's reports per business. The migration files uploaded sales and returns again from the inbox to fill them; nothing is counted twice.
Which business a product belongs to is read from the product's newest copy in `sync.master_records` (`areas`, or its type before app 0.27.0).

**Sprint 16 cloud (PostgreSQL)** — migration `S16_ProviderPortal`: `platform.accounts` gains client_number (from sequence `client_numbers`, never
reused), max_stores and max_devices (empty = the plan's); new `platform.support_visits` (reason, answer, open until, ended by). `S16_OwnerInvites`:
`portal.owner_invites` (only the hash of a link's code). Schema `provider`: its own sign-in tables, `clients` (the provider's notes) and the
functions `tm_provider` may call. Rights: `deployment/cloud/db-roles.sql`.

**Sprint 17 cloud (PostgreSQL)** — migration `S17_AdminPage`: `platform.stopped_features` (module, stopped_at; a row = off for every client) and
`platform.server_errors` (day, source, tenant, route, kind of error, count, last time; no message or value, gone after 90 days). Both are written
through functions only. `S17_ProviderAdminPage`: four functions for `tm_provider` (docs/SPRINT-17.md §4).

**Sprint 19 self-ordering (SQLite, migration `S19_SelfOrders`)** — `self_orders`: customers' own orders waiting for the cashier (number of the day,
request id unique, source, name, cart as JSON, total, status, sale_id once paid). Working notes: never uploaded, in no total or report, deleted
30 days after they close. App settings `selforder.till` (switch, time limit, pause, paired kiosks with their keys, phone menu) and `kiosk.setup` (this device is a kiosk).

**BIR compliance (Phase 4; see `docs/COMPLIANCE-PH.md`)** — `machine_registrations` (terminal_id,
min, ptu_number, ptu_date, accreditation_number, accreditation_valid_from/to, machine_serial,
supplier_name/address/tin, status) · `invoice_series` (terminal_id, series_type INV/VOID/RTN,
last_number, padding; increments only) · `grand_totals` (terminal_id, accumulated_total, z_counter,
reset_counter; increments only) · `z_readings` and `x_readings` (all fields listed in COMPLIANCE-PH §2,
immutable) · `e_journal` (terminal_id, document_type, document_number, printed_text, printed_at,
prev_hash, hash) · `reprint_logs` · `special_discount_records` (sale_id, beneficiary_type, name,
id_number_enc, tin_enc, gross, discount, vat_exempt_amount) · `discount_rules` (type, rate,
vat_exempt, eligible_categories, caps, effective_from/to) · `tax_settings` (vat_registered, vat_rate,
thresholds; effective-dated) · `retention_policies`.
`audit_logs` gains `prev_hash` and `hash` (per-terminal chain).

**Sprint 20 shared stock (migration `S20_SharedStock` in both databases, docs/SPRINT-20.md)** — PostgreSQL: sequence `sync.stock_seq`;
`reporting.stock_movements` gains seq (unique per store), device_id, user_id, unit_id, quantity_entered, document_id, reason, reversal_of_id;
`reporting.stock_levels` gains seq and set_at (the last one received counts); new `reporting.stock_balances` (tenant + branch + product: on_hand,
average_cost, movement_count; forced RLS). Rows are written only by `reporting.file_stock_movement` and `reporting.file_stock_level`, which take a lock
per business, so numbers never appear out of order. Quantity prices are filed as `price_breaks` in `sync.master_records`. Device: `sync_cursors` holds
the place in the stock list (stream `stock`); `sync_inbox` gains payload and reason and keeps changes that wait for their product. The device's
`stock_movements` holds the movements of all tills of the store, each with the device that made it.

**Sprint 21 last-piece check (server migration `S21_LastPiece`, docs/SPRINT-21.md)** — `sync.stock_holds` (tenant, branch, device, product, movement_id,
quantity, expires_at): pieces in a till's cart (movement_id zero) or sold but not uploaded yet. Working data, not a ledger: the API may delete rows.
`sync.stock_rules` (tenant + branch: last_piece_on, almost_out, offline_needs_manager, updated_by, updated_by_device, updated_at). Both forced RLS.
Device: only the setting `sync.stock_rules` in `app_settings`.

**Sprint 23 portal stock (server migration `S23_PortalStock`, docs/SPRINT-23.md)** — `reporting.portal_stock_documents` (id, tenant, branch, number unique
per store, type, supplier, reference, reason, notes, posted_at, posted_by, reversal_of_id unique). Its lines are the `reporting.stock_movements` with its id as
`document_id` and no device. Added only, never changed.

**Sprint 48 QR orders (migration `S48_StoreOrders` in both databases, docs/SPRINT-48.md)** — PostgreSQL, all forced RLS: `sync.order_branches` (settings per branch, row_version),
`sync.order_posters` (branch, name, link code, enabled), `sync.order_links` (hash of an order's link, poster, device, sent_at; 30 days, no name and no items), `sync.order_holds` (what
accepted orders hold now, replaced as one list per device). Device: `store_orders` on the ordering counter only, never uploaded; the name and number are erased 2 hours after the
order ends, the rest after 30 days.

**Sprint 49 BIR gaps (SQLite migration `S49_BirGaps`, docs/SPRINT-49.md)** — `manual_invoices` (append-only: sale, its numbers, the booklet's number unique per business, date, amount,
VAT, reason, user, approver). `terminal_registrations` + `percentage_tax` (default true), `cancelled_reference`. `discount_beneficiaries` + `child_name_encrypted`, `child_birth_date_encrypted`.
The new figures of a reading are kept in its totals; older readings have none. No change in PostgreSQL.

**Sync & config (device)** — `sync_outbox` **S1** · `sync_inbox` **S1** · `sync_conflicts` **S1** ·
`sync_cursors` **S1** · `document_sequences` **S1** (branch, terminal, doc type, prefix, next_value) ·
`app_settings` **S1**.
**Sync (cloud)** — `sync_inbox` (event_id unique, source device, processing_status) · `sync_batches` ·
`sync_change_log` (server sequence per tenant/stream for pull cursors) · `sync_conflicts`.

## Device sync tables (reference DDL — create via EF migrations)

```sql
CREATE TABLE sync_outbox (
  id TEXT PRIMARY KEY,
  event_id TEXT NOT NULL UNIQUE,
  event_type TEXT NOT NULL,
  aggregate_type TEXT NOT NULL,
  aggregate_id TEXT NOT NULL,
  schema_version INTEGER NOT NULL DEFAULT 1,
  payload TEXT NOT NULL,              -- JSON
  occurred_at TEXT NOT NULL,          -- UTC ISO-8601
  sync_status TEXT NOT NULL DEFAULT 'pending',  -- pending|sending|acked|rejected
  retry_count INTEGER NOT NULL DEFAULT 0,
  last_error TEXT,
  acked_at TEXT
);
CREATE INDEX ix_outbox_pending ON sync_outbox(sync_status, occurred_at);

CREATE TABLE sync_inbox (
  id TEXT PRIMARY KEY,
  event_id TEXT NOT NULL UNIQUE,
  stream TEXT NOT NULL,
  received_at TEXT NOT NULL,
  processed_at TEXT,
  status TEXT NOT NULL DEFAULT 'pending'
);

CREATE TABLE sync_cursors (
  stream TEXT PRIMARY KEY,
  last_sequence INTEGER NOT NULL DEFAULT 0,
  updated_at TEXT NOT NULL
);

CREATE TABLE sync_conflicts (
  id TEXT PRIMARY KEY,
  entity_type TEXT NOT NULL,
  entity_id TEXT NOT NULL,
  local_version TEXT,
  cloud_version TEXT,
  status TEXT NOT NULL DEFAULT 'pending',
  created_at TEXT NOT NULL
);
```

Enable `PRAGMA foreign_keys = ON` and WAL journal mode on every SQLite connection. The database file is
SQLCipher-encrypted (key from `SecureStorage`); columns ending in `_enc` hold field-level AES-GCM
ciphertext.

## Automatic journal postings (Phase 9)

| Event | Debit | Credit |
|---|---|---|
| Cash sale | Cash | Sales revenue (+ output tax) |
| Credit sale | Accounts receivable | Sales revenue |
| Cost of sale | COGS | Inventory |
| Purchase on credit | Inventory | Accounts payable |
| Expense paid in cash | Expense | Cash |
| Customer payment | Cash | Accounts receivable |

Account mappings are tenant configuration; treatments should be reviewed by the business's accountant.

**Sprint 28 (PostgreSQL, migration `S28_DeletedRecords`)** — `deleted_at` on `reporting.products`, `categories`, `customers` and `suppliers`. A record with
sales, stock or ledger lines gets it and stays; an unused one is deleted. `sync.master_records` keeps a mark (`deletedAt`, `erased`) for the devices
(docs/SPRINT-28.md).

**Sprint 29 (PostgreSQL, migration `S29_PortalPayables`)** — `document_id`, `reversal_of_id` (unique), `note` and `posted_by` on `reporting.supplier_ledger`,
filled only on lines written on the portal.

**Sprint 32 (PostgreSQL, migration `S32_DeliveryDrafts`)** — `reporting.delivery_drafts` (tenant and id, page that kept it last, number of items, typed
content as jsonb, when and by whom): unfinished deliveries, deleted once received. `line_remarks` (jsonb) on `reporting.portal_stock_documents`.

**Sprint 42 (PostgreSQL, migration `S42_ProductPictures`)** — `sync.picture_holders` (tenant, product, device, the picture's SHA-256, when; row-level security): which
counter has which picture. The choice itself is a master record of the kind `product_picture` (product id and hash). **The pictures are never in the database**
(owner's rule): docs/SPRINT-42.md.

**Sprint 35 (PostgreSQL, migration `S35_DeviceLog`)** — `reporting.device_log` (tenant and id, branch, device, place in the device's audit trail, when, who,
action, kind, `needs_look`, `facts` and `before` as jsonb): a cut-down copy of each device's audit trail for the owner's Logs page. Insert only for the API;
row-level security per account. On the device the place reached is one app setting, no migration.

**Sprint 39 (SQLite and PostgreSQL, migration `S39_ServiceStock`)** — `area` (one service: 1 store, 2 carinderia, 4 fast food, 8 gadgets) on the stock ledger. SQLite:
`stock_movements`, `stock_balances` (unique per branch, product and area; it also holds the low-stock level), `stock_documents` with `to_area` for a move between
services, `stock_transfers`, `price_lists` (a list of one service), and `areas` on `categories`. PostgreSQL: `reporting.stock_movements`, `stock_balances`, `stock_levels`,
`stock_holds` (area is in the keys), `portal_stock_documents` with `to_area`, and `store_services` (what the counters of a branch have switched on). The migration gives existing rows the product's first service (docs/SPRINT-39.md).

**Sprint 44 (SQLite, migration `S44_SoldAt`)** — `products.sold_at`: the branches that sell the product, as `,ID,ID,` in capitals; null = every branch. In the cloud it is
`soldAt` in the product's record (an array; empty = every branch), so no PostgreSQL migration. The migration forgets the sync place once, so products are read again.

**Sprint 51 (SQLite and PostgreSQL, migration `S51_ExpiryDates`)** — `stock_expiries` (SQLite) and `reporting.stock_expiries` (PostgreSQL, row-level security): one row per
expiration date of goods that came in: branch, product, area, `expires_on` (the last day it may be sold), quantity in base units, the movement and document it came with (null when
the date was added later), `closed_at` (taken out, removed or the delivery cancelled; never reopened) and `used_up` (a note of that database only: sold out, not looked at any more).
How much is left is **not stored**: it is worked out from the stock on hand and the movements. `stock_document_lines.expires_on` keeps the date of a draft.
`sync.stock_rules.expiry_days` is the branch's warning (default 30). The counters write through `reporting.file_stock_expiry` and `sync.set_expiry_days`.
The device migration reads the stock list from the server once more, for dates that an older version skipped (docs/SPRINT-51.md).

**Sprint 54 (SQLite and PostgreSQL, migration `S54_Deliveries`)** — `reporting.deliveries` (PostgreSQL, row-level security): the heading of every delivery from a supplier, from a
counter or the portal: number, supplier, their receipt number, area, when, `total`, `owed` (null: nobody recorded whether it was paid), `due_date`, `cancelled_at` and `seq`, its
place in the stock list. Its items are the `stock_movements` with its id (`document_id`, now indexed). `branch_deliveries` (SQLite) is the branch's copy, which comes down with the
stock list; nothing is uploaded from it. It is a projection: `reporting.settle_deliveries` works out `owed` again from `supplier_ledger` after every delivery, payment or
cancellation, and that ledger is never changed. The counters write through `reporting.file_delivery` and `cancel_delivery`. The server migration fills the table from the stored
uploads and the portal's own documents, and adds the missing `document_id` and `reversal_of_id` to older `supplier_ledger` lines. The device migration reads the stock list once
more, to get the deliveries (docs/SPRINT-54.md).
