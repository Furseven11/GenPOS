# UniversalPOS — Security requirements

Baselines: **OWASP MASVS** (Android app), **OWASP ASVS Level 2** (Cloud API and Admin portal), and the
technical/organisational measures of **NPC Circular 2023-06**. Every item here is a requirement unless
marked *later*.

## 1. Threat model (what we defend against)

| Threat | Main controls |
|---|---|
| Lost or stolen Z108 | Encrypted DB, PIN lock, device revocation, no data in backups |
| Dishonest cashier (deleting sales, unauthorised discounts/voids/reprints) | Immutable records, manager approval, audit hash chain, Z-reading reconciliation |
| Tampering with the SQLite file / clock | SQLCipher, integrity checks, server sequence numbers, clock-skew flagging |
| Stolen API tokens / impersonated device | Device enrolment keys, short tokens, rotation, revocation, rate limits |
| Cross-tenant data leak (SaaS) | Tenant from token only, composite FKs, PostgreSQL RLS, tests |
| Compromised VPS or database | Hardening, least-privilege DB roles, encrypted offsite backups, no public 5432 |
| Malicious update / leaked signing key | Signed packages + SHA-256 manifest, keystore only in CI secrets, release approvals |
| Vulnerable dependencies / leaked secrets in git | Dependabot, vulnerable-package check in CI, `.gitignore` for keys/settings (CodeQL and secret scanning deferred: paid on private repos) |

## 2. Android app (Z108)

- **Database encryption**: SQLite encrypted with **SQLCipher** (via an SQLitePCLRaw SQLCipher bundle —
  review the bundle's licence before commercial distribution). A random 256-bit key is generated per
  device on first run and stored with MAUI `SecureStorage` (Android Keystore-backed). Never derive it
  from a constant in code.
- **Field-level encryption** (AES-GCM, key in Keystore) on top for sensitive personal data: beneficiary
  ID numbers, buyer/employee TINs, government ID numbers, salaries, bank details.
  *As built (Sprint 06):* `FieldProtector` keeps a random 256-bit master key in `SecureStorage`
  (`universalpos.field.key.v1`), derives separate encryption and lookup keys with HKDF-SHA256, stores values as
  `v1:` + base64(12-byte nonce | ciphertext | 16-byte tag) (AES-256-GCM), and finds a beneficiary by an
  HMAC-SHA256 lookup of the normalised ID (letters and digits only) so the plain ID is never stored or indexed.
  Only the last 4 digits are kept in clear for masked display. Applies to SC/PWD beneficiary ID numbers and TINs and
  to buyer TINs on sales. The e-journal stores the printed text (which, once registered, includes the full ID) inside
  the SQLCipher database. To check on the Z108: AES-GCM support on its Android build.
- **No OS backups**: `android:allowBackup="false"` and data-extraction rules excluding the database
  (prevents copying data off the device with `adb backup`/cloud backup). Our own backups are encrypted
  before they leave the app (cloud sync over TLS; USB export as an AES-GCM-encrypted file with a
  passphrase).
- **Release builds**: not debuggable, trimmed/R8, no verbose logging, no personal data or secrets in
  logs, no secrets in the APK (assume it will be decompiled). The API base URL is configuration, not a secret.
- **Users**: per-user login; cashier PIN min 6 digits, passwords min 10 characters; hashed with ASP.NET
  Core Identity `PasswordHasher` (PBKDF2); **lockout after 5 failed attempts** (configurable) with
  manager unlock; **auto-lock after inactivity** (configurable, default 5 min).
- **Manager approval** (manager PIN or card) for voids, refunds/returns, price overrides, discounts
  above a threshold, reprints, drawer opening without a sale, end-of-day, and settings. Every approval is
  audited with both user IDs.
- **Permissions** are checked in the Application layer for every command, not only by hiding buttons.
- **Integrity**: `PRAGMA integrity_check` on startup (quick) and nightly (full); flag device clock
  changes (compare with last server time and monotonic counters) in the audit log.
- **Kiosk option**: support Android Lock Task mode so cashiers can't leave the POS app (setting).
- **Self-ordering kiosks** (Sprint 19, docs/SPRINT-19.md §2 and §6): the till listens on the store's network (port 5190, Beta 5191) only while
  the owner has it on, and answers private addresses only. All traffic with a kiosk is sealed with AES-256-GCM under a random 256-bit key per
  kiosk, handed over once under a key made from a one-time 12-character code (10 minutes, PBKDF2). Messages can't be read, changed or replayed.
  Without a signed-in user a kiosk can read the menu, price a cart and add an unpaid order; nothing else. Size, time and number of requests and
  orders are limited, an address that keeps trying is blocked and reported (audit `selforder.blocked`), and the cashier can pause kiosks and
  clear the list. Wrong exit PINs cost 1, 5, 15, then 60 minutes. The kiosk's page comes from the app itself on `127.0.0.1` under a random path,
  with a strict content policy; that address is the only one release builds may reach without HTTPS in the web view. **Known limit:** someone on
  the store's Wi-Fi can still disturb the connection. Keep customers on a separate guest Wi-Fi.
- **QR menu on customers' phones** (same section, step 2): plain HTTP on the store's network under a secret path from the QR code, because phones
  trust no certificate of a till. A phone can read the menu board, price a cart and have one unpaid order; limits per phone, address and in total.
  Off by default. Over the internet (step 3) the same page comes from the Cloud API under `/api/m/…`: the only customer-facing addresses of the
  server without a sign-in. They never use the database, are rate limited, pass four kinds of requests to one till, and never show what a till
  sends as a page. The Wi-Fi password on the poster is public by intent: use a Wi-Fi made for customers.
- Optional: `FLAG_SECURE` on payroll and customer-detail screens (blocks screenshots).
- *Later*: certificate pinning with a backup pin, once the domain and certificates are stable.

## 3. Device enrolment and sync

- A terminal is enrolled with a **one-time activation code** generated in the Admin portal (short-lived,
  single use). On enrolment the device creates a key pair (Android Keystore) and registers its public
  key; the server issues device credentials bound to tenant, branch and terminal.
- **Tokens**: access tokens ≤ 15 minutes; refresh tokens rotated on each use, bound to the device, revoked
  on reuse detection, and stored in `SecureStorage`.
- **Revocation**: the portal can revoke a lost device; the next sync is refused and the device locks to
  read-only after a configurable grace period. Local unsynced data is preserved, never wiped remotely
  without explicit owner action.
- **Sync batches** carry `event_id` (idempotent) and are signed by the device key; the server verifies
  signature, device status, tenant/branch scope and schema version before accepting.
- TLS 1.2+ only (HTTPS everywhere, HSTS on the portal).
- "Start offline" businesses have no cloud credentials until linked; linking requires an activation code.

**As built in Sprint 02:**

| Item | Implementation |
|---|---|
| Activation codes | `XXXX-XXXX-XXXX` from a 31-character alphabet, stored only as SHA-256, single use, default 24 h. Kinds: `link-business` (owner links an offline business) and `join-branch` (new device joins a store). Created with the server-side `admin` CLI until the portal exists (Phase 8). |
| First user of a joined device | From 0.28.0 the device downloads the Owner's record and the person holding the device code sets the Owner's PIN and password for that device (`JoinedOwnerHandler`). The code is the proof: only the owner's portal sign-in (password + 2FA) or the server's admin command makes one. **Whoever uses a device code becomes Owner on that device**, so the owner uses it personally and never sends it to staff. Works only while nobody ever had a PIN or password or signed in there; a PIN or password reset from the portal does not reopen it. Audited as `user.owner_set_up_on_device`. No credential or hash is downloaded. |
| Device key | ECDSA P-256. Android Keystore (`SHA256withECDSA`, non-exportable); Windows CNG software KSP, non-exportable, current user. Public key sent as SPKI; enrolment request signed (DER) over a canonical JSON payload. |
| Access token | ES256 JWT, 10 min, issuer `universalpos-cloud`, audience `universalpos-device`, claims `device_id`, `tenant_id`, `branch_id`. Device status checked on every request, so revocation is immediate. |
| Refresh token | 256-bit random, stored as SHA-256 on the server, 30 days, rotated on every use. Refresh needs a server nonce signed by the device key (proof of possession). Reusing a spent token revokes the whole token family, with one exception (0.26.1): if no later token was ever used, the answer was lost on the way, so the device (proved by its key) gets a new token and the unused one is revoked. |
| Revocation | `admin device revoke` → 401 `device_revoked` on the next call; the device records it, audits it, and becomes read-only after the grace period. No remote wipe. The owner can reconnect it, also while read-only, with a device code for the same store and the owner password; it gets a new key. Refused when another counter continues its receipt numbers. |
| Rate limits | per IP: enrol 10/min, token 60/min; per device: sync 300/min (configurable `RateLimits:*`). |
| Sync scope | `POST /api/sync/push` takes tenant, branch and device from the token, never the body; a batch for another device gets 403. Batch signing comes with Phase 6. |

Local access control (Sprint 02): PINs and passwords hashed with ASP.NET Core Identity `PasswordHasher` (PBKDF2);
failed-attempt counts and lockouts stored in the database; manager approvals single-use and short-lived (in memory);
permission checks in the Application layer for every command; denials and approvals written to the audit chain.

Fingerprint (0.30.0, `FingerprintHandler`, `AndroidFingerprintVault`), Android 10+ with a strong (class 3) reader:
- Android never says which saved finger was used, so a device holds fingerprint sign-in for **one** user, turned on by that user with
  their PIN (wrong PINs count towards lockout). The screen warns that every finger saved in the phone opens that account.
- What the finger opens is the user id and a SHA-256 of the PIN hash, encrypted with an Android Keystore AES-GCM key that works once per
  accepted finger. The phone's secure hardware does the check; there is no "accepted" flag to fake. The ciphertext is in SecureStorage.
- Turned off by itself when the PIN is changed or reset (also from the portal), and by Android when a finger is added.
- Lockout, disabled users and store access apply as with a PIN. Manager approvals never take a fingerprint. Not in backups.
- Audited: `user.fingerprint_turned_on`, `user.fingerprint_turned_off`, and `method` on `session.signed_in` and `session.resumed`.

## 4. Cloud API and Admin portal

- Tenant, branch and permissions are derived from the authenticated principal; client-sent IDs are
  checked against it, never trusted.
- **PostgreSQL Row-Level Security** on tenant tables (set `app.tenant_id` per connection) as defence in
  depth; composite tenant foreign keys.
- EF Core parameterised queries only; no string-built SQL. FluentValidation on every request;
  request-size limits; ASP.NET Core **rate limiting** on auth, enrolment and sync endpoints.
- **Admin portal**: owner/admin accounts require **MFA (TOTP)**; strong password policy; session timeout;
  anti-forgery tokens; secure, HttpOnly, SameSite cookies; Content-Security-Policy and standard security
  headers; restrictive CORS.
- Errors returned as ProblemDetails without stack traces; full details only in server logs.
- Structured logs (Serilog) with personal data masked; security events (failed logins, lockouts,
  revocations, permission denials, unusual sync volumes) raise alerts.

## 5. Audit trail integrity

- Audit entries are append-only. Each entry stores `hash = SHA-256(previous_hash + canonical entry)`
  per terminal; the chain is verified on sync and in a scheduled cloud job. A broken chain raises an alert
  and appears in backend reports.
- Same approach for the e-journal. Grand total and Z-counter changes are only ever increments recorded
  in the chain.

## 6. Server (Hostinger VPS) — at deployment phase

- Ubuntu LTS, automatic security updates, SSH **key-only**, root login disabled, non-standard admin user,
  `ufw` allowing only 22 (restricted source if possible), 80, 443; `fail2ban`.
- Nginx with Let's Encrypt TLS for `pos.fourseventechnology.com`; API and PostgreSQL in Docker;
  **PostgreSQL never exposed publicly**. Full steps in `docs/DEPLOYMENT.md`.
- Separate DB logins (Sprint 11, `deployment/cloud/db-roles.sql`): `tm_migrate` (DDL), `tm_api` and `tm_portal` (rows only,
  RLS forced, can't switch it off), `tm_support` (all accounts, only in the short-lived container of `tm-admin.sh`, every
  command audited). No service uses the superuser.
- Provider portal (Sprint 16, `docs/SPRINT-16.md`): a separate site on 127.0.0.1, opened through SSH or, if switched on, over TLS
  by the devices on the firewall's list (`06-provider-lan.sh`; never the internet), with password + single-use authenticator
  code, asked again for risky changes. `tm_provider` has no right on client tables; `tm_visit` reads report columns of one business only
  while `platform.visit_open()` is true, which only that business's owner can start. `ProviderSeparationTests` lists every right: a new one
  fails the test and is a privacy decision. Client reset links are made and emailed by the owner portal; the provider never sees them.
- Problems and the off switch (Sprint 17, `docs/SPRINT-17.md`): the provider sees which client an error happened to, but only a fixed word or the
  page's route and the kind of error, never its message. Switching a feature off for everyone needs the authenticator code; the database refuses
  it for ways of selling.
- App errors (Sprint 18, `docs/SPRINT-18.md`): a device reports class, method, error type and app version only. `AppProblemDto.IsClean` checks that
  on the device and again on the server; the text of an error never leaves the device. `tm-watch.sh` emails the owner when the server or a
  backup fails. The log files of 30 days are one volume per part, so the owner portal can't read the provider portal's.
- Device licence (Sprint 11): signed with the ES256 device-token key over `upos-licence-v1`, bound to device and tenant. It limits
  what a plan includes; it is not copy protection. Someone who controls the device can remove it, and an unlinked install has none.
- The machine id for "one trial per device" leaves the device only as a SHA-256 hash and is used for nothing else.
- Forgotten portal password (docs/SPRINT-22.md): an emailed link, once, 60 minutes, changes the password only; the authenticator code is still
  asked. The page and its speed are the same for every address, and an owner without an authenticator on an unproved address gets no link.
- "Remember this device" on the owner portal (docs/SPRINT-26.md, asked for by the owner Dec 29, 2026): the authenticator code is a second step per
  *browser*, at least every 15 days (`Portal:RememberDays`, 0 = every sign-in), not per sign-in. Opt-in, password always asked; a 256-bit secret in
  an HttpOnly, Secure, SameSite=Strict cookie, only its SHA-256 on the server; fixed end; ended by a new password or any reset through the security
  stamp; the owner can forget one or sign out everywhere else; all audited. The provider portal has no such thing and must not get it.
- Public sign-up (Sprint 11): off by default and refused without HTTPS, mailbox and Turnstile; email code hashed, 15 minutes, 5 tries; limits per
  internet address and email address; no page tells whether an address has an account; the portal login can only open a trial, never
  change a plan. The Content Security Policy allows `challenges.cloudflare.com` only when Turnstile is on. Emails are sent in the
  background, over TLS only, and addresses are not logged.
- QR orders (docs/SPRINT-48.md): the only part that strangers use without signing in. Own address with nothing else on it, at tm-edge and again in the API (`OrderHosts`); the API
  and the portal accept only their own host names (`AllowedHosts`). No Turnstile keys = no ordering. Limits per network (/64), poster and branch. Links are 128-bit random, order
  links are kept as a hash, and the log masks them. Names and numbers stay on the one counter and are erased after the order; stock is held only after staff accept.
- Portal cookies start with `__Host-` over HTTPS, so no other site of the domain can set them. New cookies must go through `PortalCookies.Name`, with Path=/ and no Domain.
- Secrets in environment files readable only by the service user (mode 600) or Docker secrets; never in
  the repo or images.
- **Backups**: nightly encrypted dumps (plus WAL archiving *later*) copied off the VPS; retention aligned
  with `docs/COMPLIANCE-PH.md` §5; **restore tested monthly** and recorded.
- Uptime and disk monitoring with alerts.

## 7. Source code, CI and releases

- Private repo; `main` protected (CI must pass; no force-push). Enable **Dependabot** alerts/updates (free).
- **No paid tools or subscriptions** (owner decision, Dec 2026). CodeQL code scanning and secret scanning with push
  protection require GitHub's paid Code Security / Secret Protection on a private repository, so they are
  **deferred**. Dependencies are covered by Dependabot plus the vulnerable-package gate below; secrets are kept out by
  `.gitignore` rules, user-secrets/env vars and review. Revisit if the repo becomes public or the owner opts in.
- CI runs `dotnet list package --vulnerable --include-transitive` and fails on high/critical findings.
- GitHub Actions pinned to commit SHAs; minimal `permissions:` per workflow.
- Android release keystore and Windows signing certificate only in GitHub Actions secrets and an
  offline backup held by the owner.
- Update manifest lists version, channel, SHA-256 and `bir_accredited_version`; the app verifies hash
  and package signature before installing and refuses downgrades below the minimum schema version.

## 8. Incident and breach runbook (summary)

1. Contain: revoke affected devices/tokens, rotate keys/secrets, block attacker access.
2. Assess within hours: what data, how many people, sensitive or not, real risk of harm.
3. If notifiable under the Data Privacy Act: notify the **NPC and affected data subjects within 72 hours**
   of knowledge/reasonable belief (NPC Circular 16-03), via the NPC's breach notification system.
4. Preserve evidence (logs, audit chains), remediate, document, and review.
The system provides: security-event log export, list of affected records/data subjects per incident, and
device/token revocation tools.

## 9. Security work per sprint

- **Sprint 01**: SQLCipher-encrypted local DB with Keystore-held key, `allowBackup=false`, secrets out of
  repo, CI security checks (vulnerable packages, Dependabot config; CodeQL deferred, see §7), audit-log table with hash
  chain skeleton.
- **Phase 2**: users, PIN/lockout/auto-lock, permissions, manager approval, device enrolment, tokens.
- **Phase 4**: invoice series, grand total, X/Z readings, e-journal, reprint controls (with
  `docs/COMPLIANCE-PH.md`).
- **Sprint 08d**: e-wallet/bills customer numbers are AES-GCM field-encrypted, shown masked (•••• 1234); the full
  number needs `services.manage` (or approval) and is audited. Service voids need `services.void`; a fee below the
  fee table, wallet top-up/withdraw/reconcile and fee changes need `services.manage`.
- **Sprint 09**: backup files (`.tmbak`) are encrypted end to end with the owner's passphrase: PBKDF2-SHA256 (310,000
  iterations, random salt) → AES-256-GCM in 1 MiB chunks whose tags cover the header, chunk index and last-chunk flag
  (tamper, swap and truncation are detected). Inside: a SQLCipher copy under a random key, photos, and the field key;
  no business data in clear. Opened files go only to the private cache folder (zip only; keys in memory) and are
  deleted after use. The automatic-backup passphrase is kept in SecureStorage. A restore keeps a safety copy of the
  replaced database and field key; the old device's cloud token is never restored. A moved device is read-only.
  Restore/move need `backup.restore` (Owner/Admin); on a device not yet set up, the passphrase is the gate.
- **Sprint 16**: provider portal without access to clients' records; support visits the client's owner allows, 1 hour, logged per page.
- **Sprint 30**: moving a device to another branch needs a one-time code from the portal and the owner password on the device. The old credential is revoked,
  the new branch gives a new one. The old encrypted database stays on the device as `*.kept`.
- **Sprint 45**: only an owner transfers a device to another account or resets it, with the owner password. The old credential is revoked, no record goes along,
  and the old account is not told where the device went. `POST /api/devices/code` tells the holder of a valid code its business and branch; same rate limit as enrolment.
- **Sprint 48**: public QR ordering on its own address, host names and `__Host-` cookies.
- **Phase 6–7**: signed sync, RLS, rate limiting, revocation.
- **Phase 8**: portal MFA, security headers. **Phase 10**: signed releases, accredited channel.
- **Before any real business use**: run the MASVS/ASVS checklists, a dependency audit, a restore test,
  and a penetration test of the API and portal.
