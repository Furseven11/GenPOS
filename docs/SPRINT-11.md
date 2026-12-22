# Sprint 11 — Owner sign-up and free trial (plan, approved Dec 22)

Status: **APPROVED by the owner Dec 22 with all suggested answers** (option A, 30-day trial with 1 store and 1 device,
7 days' grace, upgrades approved by hand, build after Sprint 10 Step 4). Sign-up codes are sent from
**`possupport@fourseventechnology.com`** (Hostinger mailbox; its SMTP password goes only in the server `.env`). Nothing
was built when this was approved; see §8 for what is built. Going live depends on Sprint 10 Step 4 (portal
online over HTTPS at `pos.fourseventechnology.com`), because sign-up and Google sign-in need a public HTTPS address.

## 1. What the owner asked (Dec 22)

- Store owners who want TindahanMate can **create their own account** on the portal, by email or **with Google**.
- **2FA for everyone** (authenticator app), also after Google.
- They can **try a trial**: a basic, light version of the system.
- **Each account's data is separated at the database level** and never meets another account's data.
- Staff and managers still get no portal accounts (portal = owners only). Billing is still out of scope (CLAUDE.md).

## 2. How sign-up fits what already exists

Today a business is born on a device ("Start offline") and joins the cloud when the device links with a one-time
**Link business** code that only the server admin can make. Sign-up replaces that admin step:

1. **Sign up** on the portal: email + password, or Google. Accept the terms and privacy notice (Data Privacy Act).
2. **Verify the email**: Google already did; for email sign-up a 6-digit code is sent from
   `possupport@fourseventechnology.com` (Hostinger SMTP, free with the current plan; password only in the server `.env`).
3. **Set up the authenticator** (same page as today's first setup). No portal access without it.
4. The portal shows a **Link business code** for the new account. On the device: *Settings › Link to account* (already
   built in Sprint 02). The device's offline business becomes this account's business, and its records start uploading.
5. More stores and devices: the existing **join codes** on the Devices page, within the plan's limits.

Nothing changes for the owner's own business: it stays on its own (unlimited) plan, set by the admin CLI.

## 3. Keeping each account's data apart

| Option | How | Memory on this server | Upkeep | Verdict |
|---|---|---|---|---|
| **A. One database, row-level security (RLS)** | Every table has `tenant_id`; PostgreSQL itself refuses rows of another account; the API and portal log in as roles that can't switch it off | No extra | One set of migrations | **Recommended** |
| B. One schema per account | Same database, separate tables per account | Small | Migrations run once per account; reports across accounts harder | No |
| C. One database per account | Separate PostgreSQL database each | ~10–20 MB per account, connection pool each | Migrations, backups, monitoring × accounts | Only for a large paying customer later |

Option A in detail (also closes the security audit's finding 5):
- **Three database logins**: `tm_migrate` (changes tables, used only by migrations), `tm_api` and `tm_portal` (read and
  write rows only, `NOBYPASSRLS`, not owners of the tables). Today everything uses one login.
- `ENABLE` + `FORCE ROW LEVEL SECURITY` on every tenant table, policy `tenant_id = current_setting('tm.tenant_id')::uuid`.
- The account is set **per connection use** from the signed-in device or owner (never from what the request says), with
  `set_config('tm.tenant_id', …)` before the first command each time a connection is taken from the pool (also when there
  is no account, and again after a rollback), so a pooled connection can't carry it into the next request. (The plan said
  per transaction; most reads run outside one, so this covers more. Tested with a pool of one connection.)
- If the setting is missing, the policy matches **nothing** (fails closed).
- Admin CLI keeps a separate, audited cross-account login for support (parked records, device list).
- **Tests**: for every table, account B tries to read, change and count account A's rows through the API, the portal
  and raw SQL as `tm_api`/`tm_portal`; all must see zero. CI fails if a new table has `tenant_id` but no policy.
- Backups stay one encrypted dump; restore-one-account is a documented script.
- On the device nothing changes: one business per device database, already encrypted with SQLCipher.

## 4. The trial ("basic, light version")

Suggested defaults — the owner can change any of them; all are **plan settings on the server**, not constants in code.

| Question | Suggested default |
|---|---|
| Trial length | **30 days** |
| Stores / devices | **1 store, 1 device** |
| Features in the trial | Sell (till, receipts, discounts incl. SC/PWD), products and barcodes, inventory, cash drawer and X/Z readings, basic reports, upload to the cloud, owner portal dashboard |
| Not in the trial | More stores/devices, carinderia, e-wallet and bills, utang/credit, suppliers and payables, product import, central management (Step 3) |
| Trial's printed documents | Always `NOT AN INVOICE` (a trial device has no BIR PTU/MIN, which is already the rule) |
| When the trial ends | **7 days' grace**, then the device stops new sales; everything stays viewable and exportable, and **no record is deleted** (BIR retention). The portal stays readable. Selling resumes as soon as the owner moves the account to a paid plan |
| Who moves an account to paid | **The owner (you)**, in the admin CLI (later a portal admin page). Payment is outside the app for now |
| One trial per business | One trial per verified email and per device; a second trial on the same device is refused |

This needs the **device licence** from the deferred licensing plan (Dec 14): the server signs a small licence for each
device (plan, features, expiry); the device checks it offline and renews it on each upload. That part of the
licensing plan comes into this sprint; per-plan device limits come with it.

## 5. Protection for a public sign-up page

- Sign-up opens only with Step 4's HTTPS; `Portal:SignUpOpen=false` by default, switched on by the owner.
- **Cloudflare Turnstile** (free) on sign-up and sign-in against bots; rate limits per IP and per email.
- Sign-up never reveals whether an email already has an account.
- Accounts not verified in 24 hours are removed (they hold no business data yet).
- New-account and trial-end notices go to the owner's admin email.
- Privacy notice and terms pages (draft text for the owner's lawyer or tax practitioner to check).

## 6. Order of work (each step tested by the owner before the next)

1. **Data separation (option A)**: database logins, RLS on every table, cross-account tests. No visible change.
2. **Plans and device licence**: plan table (Owner/unlimited, Trial, later paid plans), licence signed by the server,
   app 0.23.0 checks it (features off, trial-end banner, grace, then no new sales).
3. **Sign-up**: email + password with email code, or Google; terms/privacy; authenticator; Link business code page.
4. **Owner admin**: CLI to list accounts, extend a trial, move to a plan, suspend (audited).

## 7. Questions for the owner (answered Dec 22: yes to all suggestions; sender possupport@)

1. Option A (one database with RLS) for keeping accounts apart? (Recommended.)
2. Trial: 30 days, 1 store, 1 device, the feature list in §4? Anything to add or remove?
3. After the trial: 7 days' grace, then no new sales but everything viewable? Or keep selling and only stop uploads?
4. You approve paid upgrades by hand (no billing yet)?
5. Email sign-up codes sent from your Hostinger mailbox (which address)? Or Google-only sign-up at first?
6. Does this sprint start after Sprint 10 Step 4, as planned? (Sign-up can't open before HTTPS.)

## 8. As built

The owner asked on Dec 22 to go on, so the four steps are built one after the other, each its own commit, and are tested in
this order. Sign-up stays closed (`Portal:SignUpOpen=false`) until Sprint 10 Step 4 is live.

### Step 1 — data separation (server only, no app change)

- Rules, logins and functions: `docs/DATABASE.md`, `docs/SECURITY.md` §6, `deployment/cloud/README.md`.
- The API takes the account from the device's token, the portal from the owner's sign-in cookie. Uploads are filed account by
  account; a record that points into another account is set aside, never filed.
- Tests: `AccountSeparationTests` (every table, both logins, reads, changes, inserts, moving a row, switching the rules
  off, one shared connection); the API and portal test suites run with the restricted logins.
- Adding `tm-backup.sh restore-account`.

#### Step 1 test

0. Back up first: `tm-backup.sh run`, then `tm-backup.sh status` says OK.
1. Update the server as `fursevenpos`. The new script must be there before it runs, so this first time get the code by hand:

   ```bash
   cd /srv/tindahanmate/app && git fetch origin && git checkout claude/project-thread-enc1gj && git pull --ff-only
   BRANCH=claude/project-thread-enc1gj bash deployment/cloud/scripts/install.sh
   ```

   (After the pull requests are merged, leave `BRANCH=...` out and use `main`.)
   `install.sh` says "Database logins and rights are set." twice and "The database is up to date."
2. `tm-admin.sh device list` and `sync status` show the same devices and counts as before.
3. Portal: sign in; the dashboard, reports, products and staff show the same as before.
4. On the PC make a sale and press Sync now: it uploads and shows on the dashboard.
5. `tm-backup.sh verify` says OK.

### Step 2 — plans and the device licence (server, portal and app 0.23.0)

- **Plans** are rows in `platform.plans`: `UNLIMITED`, `PAID` and `TRIAL` (values of §4). Every business linked before this
  step is `UNLIMITED`, and so is one linked with `activation-code create --kind link-business` unless `--plan` is given.
- **Trial start**: the 30 days count from the first device's link, not from sign-up. The device sends a hash of its machine id,
  so a device gets one trial, also after a reinstall. An app older than 0.23.0 can't start a trial.
- **Licence**: the server signs plan, features, limits and end date for one device with its device-token key. The app gets it
  when linking and renews it with every upload run, checks it offline, and ignores one that is changed or for another device.
- **What the app does with it**: plan features left out are refused with "not in your plan" (viewing, collecting and voiding what
  exists stays open), a notice on Home from 7 days before the end, 7 days' grace, then no new sales. Viewing, returns, readings,
  exports, backups and uploads always work. Setting the clock back doesn't make a trial longer.
- **Without a licence nothing is limited**: a business that was never linked ("Start offline"), or a server without this step.
  So a trial's limits start when the device is linked. Limiting unlinked installs is the open question of the licensing plan.
- **Portal**: the Devices page shows the plan and refuses a join code above the device limit; Products, Staff and Lost edits are
  left out on a plan without central management.

#### Step 2 test

1. Update the server first, then build and install app 0.23.0 on the PC.
2. Press Sync now, open *Settings › Cloud account*: it shows plan **Unlimited**. Selling, carinderia, utang and the portal work
   as before.
3. Trial, on a **test** install only (a second Windows account or a phone, not the PC with your data):
   `tm-admin.sh activation-code create --kind link-business --plan TRIAL --hours 24 --note "Trial test"`, start a new business
   offline, link it with the code.
4. That device now says **Free trial**; carinderia, e-wallet, charging to utang, suppliers and product import are refused; a normal
   sale works and uploads.
5. Try to link the same device to a second trial (new code, new business): refused.

### Step 3 — sign-up (server and portal only)

- **Closed by default.** `SIGNUP_OPEN=true` opens it, and the portal then refuses to start without HTTPS, the mailbox and the
  Turnstile keys. How to open it: `deployment/cloud/SIGN-UP.md`.
- **By email**: address, own password, terms. A 6-digit code is sent; it works 15 minutes and 5 tries. Only then are the account
  and its owner made. **By Google**: the address Google verified, terms, no password.
- **Then the authenticator**, with the setup page that already existed. Until it is on, no portal page opens.
- **Then the link page**: a one-time link code, the installers, and what to do on the device. Every portal page leads there until the
  first device is linked. The next request after that opens the business.
- **An address that has an account** gets the same page at the same speed; only the email to that address says so. Sign-in too now gives
  one answer for a wrong password, a locked account and an unknown address.
- Limits: 15 sign-up and 30 sign-in forms per internet address (per hour, per 5 minutes), 3 emails an hour and 6 a day per address, 80 a
  day in all. Sign-ups that aren't confirmed are removed after 24 hours.
- New package **MailKit** (free, MIT): .NET's own mail client can't use the encrypted port 465 of the mailbox.
- Not built: "forgot password" by email. The owner writes to possupport@ and you reset it on the server.
- Tested here with a stand-in mailbox, robot check and Google answer. The real Hostinger mailbox, Turnstile and Google can only be
  tried once Step 4 of Sprint 10 is live.

#### Step 3 test

1. Now, on the office network: `http://192.168.1.78:5083/signup` says sign-up is not open yet; your own sign-in works as before.
2. After Sprint 10 Step 4: follow "Try it" in `deployment/cloud/SIGN-UP.md`.

### Step 4 — accounts and plans for the server owner

- `tm-admin.sh account list | extend | set-plan | suspend | resume` and `plan list | set` (table in `deployment/cloud/SIGN-UP.md`). Only
  the support login can change an account, and every command is in the audit log.
- Emails to `PORTAL_ADMIN_EMAIL`: each new account, and once for each account 5 days before its end date.

#### Step 4 test

1. `tm-admin.sh account list` shows your business on UNLIMITED, state active.
2. With the trial test device of Step 2: `account extend --business <CODE> --days 5`, press Sync now on it; *Cloud account* shows the
   new date.
3. `account suspend --business <CODE>`, Sync now: a new sale is refused, old sales open. `account resume`, Sync now: selling works.
4. `account set-plan --business <CODE> --plan PAID`, Sync now: carinderia and utang can be used.
