# Sprint 02 — Identity, access control and device enrolment

Goal: every action on the device is done by a **signed-in user with a role**. The owner account is created
during "Start offline", cashiers sign in with a PIN, the app locks itself after inactivity or too many
wrong PINs, permissions are enforced in the Application layer, and protected actions ask for a
**manager's approval**. The owner can edit the business profile, branches, users, roles and security
settings. All of that works with **no internet**.

When the internet is available, a device can be **enrolled** in the cloud with a one-time activation
code: an offline business is linked to a new cloud account ("Link to account" in settings), or a new
device joins an existing account's branch ("Link to account" at first run). The device holds a key pair
whose private key never leaves it, gets short-lived access tokens and rotating refresh tokens bound to
that key, and can be revoked remotely. The sync push endpoint then accepts only enrolled devices and takes
tenant, branch and device from the token.

This is roadmap **Phase 2** (`docs/ARCHITECTURE.md` §8) and the "Phase 2" line of `docs/SECURITY.md` §9.
The owner chose (Dec 12, 2026) to build the local and cloud halves in one sprint. Work is ordered so the
local half (tasks 1–10) is finished and tested before the cloud half (tasks 11–17) starts.

**Not in this sprint:** products, prices, stock, sales, payments, receipts, cash sessions, invoices, sync
*processing* on the server and pull (Phase 6), automatic sync and replication of users between devices
(Phase 7), signed sync batches and PostgreSQL RLS (Phase 6–7, `docs/SECURITY.md` §9), Admin portal login
and MFA (Phase 8), Android Lock Task (kiosk) mode, store-local Wi-Fi sync.

## Status

Approved by the owner on Dec 12, 2026, with device enrolment added. Builds on Sprint 01 (PR #1); the Z108
checks deferred from Sprint 01 (see `docs/SPRINT-01.md`) are re-checked on the device at the end of this
sprint.

**Build status (Dec 12):** tasks 1–18 and 21 done in PR #3. The app screens compile only in CI (no MAUI
workload in the cloud session). Waiting on the owner's PC (task 19) and the next Z108 visit (task 20).

## Design summary

| Topic | Decision |
|---|---|
| Users | Account-wide (`tenant_id`), access per branch through `user_branches`. Username unique per tenant. Status Active / Disabled. A user is never deleted, only disabled (audit and future sales reference them) |
| Credentials | **PIN** (≥ 6 digits) for quick sign-in on the POS; **password** (≥ 10 chars) required for Owner and Admin, optional for others. Hashed with ASP.NET Core Identity `PasswordHasher<T>` (PBKDF2) behind an `ICredentialHasher` abstraction. Plain PINs/passwords are never stored or logged |
| Roles | Seeded system roles **Owner**, **Admin**, **Manager**, **Cashier**. Owner always has every permission and can't be edited or removed from the last owner. Other roles' permission sets are editable data. Custom roles: create/rename/disable |
| Permissions | A fixed catalogue of permission keys in code (`users.manage`, `roles.manage`, `branches.manage`, `business.edit`, `settings.edit`, `security.unlock_user`, `audit.view`, `business.link`, …); later sprints add `sales.void`, `sales.refund`, `price.override`, `discount.large`, `receipt.reprint`, `drawer.open_no_sale`, `day.end`. Which role has which key is data |
| Enforcement | Every command handler calls `IAuthorizationService.EnsureAsync(permission)` against the signed-in user and the **active branch**; denial throws `ForbiddenException` and writes an audit entry. Hiding buttons in the UI is a convenience only |
| Manager approval | When the signed-in user lacks a permission that is marked *approvable*, the UI asks for a manager's username + PIN. The Application layer verifies the approver has the permission at the active branch and issues a **single-use, short-lived approval** (permission, approver, requester, expiry 2 min) that the command consumes. Audited with both user IDs. In this sprint it protects settings and user management; later sprints reuse it for voids, refunds, reprints, etc. |
| Lockout | Failed sign-ins counted per user in the database (survives restart). After **5** (configurable) the user is locked until a user with `security.unlock_user` unlocks them. The counter resets on success. Owner lockout: unlock with the owner password instead of a PIN |
| Auto-lock | After **5 min** (configurable) without touch/keyboard input the app shows the lock screen; the same user resumes with their PIN or another user signs in (switching user signs out the first). Auto-lock also on app resume from background beyond the timeout |
| Security settings | `business_settings` rows, versioned and effective-dated like other configuration: lockout attempts (3–10), auto-lock minutes (1–30), minimum PIN length (6–12; never below 6), approval expiry. Changing them needs `settings.edit` and is audited with old/new values |
| Session | `ICurrentSession` (user, active branch, device, signed-in at) held in memory only; nothing about the session is written to `SecureStorage` in this sprint. App restart → sign-in screen |
| Existing installs | A device that ran Sprint 01 already has a business but no users. After the migration the app opens **"Create owner account"** before anything else; the business data and outbox rows are kept |
| Audit | Hash-chained `audit_logs` entries for: sign-in, sign-out, failed sign-in, lockout, unlock, auto-lock, user created/changed/disabled, PIN/password changed (no values), role and permission changes, branch and business edits, settings changes, approval granted/denied, permission denied |
| Sync | Users, roles, role permissions, user branches, branches, business profile and settings are **master data**: each change writes an outbox event in the same transaction with a `row_version`. **Credential hashes are not put in outbox payloads in this sprint** (see open question 1) |

### Cloud half: enrolment and tokens

| Topic | Decision |
|---|---|
| Activation codes | 12 characters from an unambiguous alphabet (no 0/O/1/I), shown as `XXXX-XXXX-XXXX`, ≥ 60 bits random. Stored only as a SHA-256 hash. **Single use**, expire after 24 h (configurable). Two kinds: **link-business** (creates a new cloud tenant from an offline business) and **join-branch** (bound to an existing tenant + branch). Verification attempts are rate-limited per IP and per code prefix |
| Who creates codes | Until the portal has login and MFA (Phase 8), codes are created with an **admin CLI** built into Cloud.Api: `dotnet UniversalPOS.Cloud.Api.dll admin activation-code create --kind link-business` (or `--tenant <code> --branch <code>`), run by the owner on the PC/server. Same CLI: `admin device list`, `admin device revoke <id>`. No HTTP endpoint creates codes or revokes devices yet, so there is no new remote admin surface |
| Device key | On enrolment the device creates an **ECDSA P-256** key pair: Android Keystore (non-exportable), Windows CNG persisted key (per user). Only the public key (SPKI) is sent. Behind `IDeviceKeyStore` (create, get public key, sign) so tests use an in-memory key |
| Enrolment | `POST /api/devices/enrol` with the code, device/tenant/branch records (link-business) or just the device record (join-branch), the public key, and a signature over the request with the new key. Server checks code, kind, expiry and signature, creates or matches tenant/branch/device (device-generated UUIDs kept; a tenant/branch id already used by another account is rejected), stores the public key, marks the code used, audits, and returns an access token, a refresh token and, for join-branch, a snapshot of the tenant, business profile and branch |
| Access token | JWT, **10 min** lifetime (≤ 15 per `SECURITY.md`), signed **ES256** with a server key from user-secrets/environment (never the repo). Claims: device id, tenant id, branch id, token kind `device`. Validated by `Microsoft.AspNetCore.Authentication.JwtBearer` |
| Refresh token | 256-bit random, opaque, stored hashed with a family id and the device id. `POST /api/devices/token` needs the refresh token **and** a fresh signature by the device key over a server-issued nonce (proof of possession). **Rotated on every use**; presenting an already-used token revokes the whole family and flags the device (reuse detection). 30-day sliding lifetime (configurable). Kept on the device in `SecureStorage` only |
| Revocation | `admin device revoke` marks the device and its tokens revoked. Token refresh and push then return 401 with a `device_revoked` problem type. The app shows a "Device revoked" banner, keeps all local data, and after a configurable grace period (default 24 h) the Application layer refuses write commands (read-only). Re-enrolment needs a new code |
| Push | `POST /api/sync/push` requires a device access token. Tenant, branch and device come from the token; `PushBatchRequest.DeviceId` must match it or the batch is rejected. Idempotency by `event_id` unchanged. Signature of batches stays in Phase 6–7 |
| Rate limits | ASP.NET Core rate limiter on `/api/devices/enrol`, `/api/devices/token` and `/api/sync/push` |
| App side | Device credentials (device id, refresh token, server key id) in `SecureStorage`; access token in memory only. A `DeviceTokenHandler` (`DelegatingHandler`) adds the bearer token and refreshes it on 401. "Link to account" needs `business.link` (Owner) and re-entry of the owner password |
| Joining device users | Users do not replicate between devices until Phase 7. A device that joins a branch gets the business snapshot and then creates its own local **Admin** user for that branch, exactly like the owner step at "Start offline". The second owner role is not created on joined devices |

### Cloud database changes (PostgreSQL migration `S2_DeviceIdentity`, schema `identity`)

`activation_codes` (id, code_hash unique, kind, tenant_id null, branch_id null, expires_at, used_at,
used_by_device_id, created_at, created_by, note), `device_credentials` (device_id, tenant_id,
public_key_spki, algorithm, status, enrolled_at, revoked_at, revoked_reason), `device_refresh_tokens`
(id, device_id, family_id, token_hash unique, issued_at, expires_at, used_at, revoked_at),
`device_nonces` (device_id, nonce_hash, expires_at). Tenant-owned rows keep composite `(tenant_id, …)` keys
as in Sprint 01. Device-side SQLite gets `app_settings` keys for the cloud link (linked_at, cloud base URL,
revoked_at); no secrets in SQLite.

### Database changes (SQLite migration `S2_Identity`)

New tables from `docs/DATABASE.md` "Identity & devices": `users` (username, display_name, pin_hash,
password_hash, status, failed_attempts, locked_at, last_sign_in_at, row_version), `roles` (code, name,
is_system, status, row_version), `role_permissions` (role_id, permission_key), `user_roles`
(user_id, role_id, branch_id nullable = all branches), `user_branches` (user_id, branch_id),
`business_settings` (key, value, version, effective_from, updated_by). New columns: `row_version` on
`business_profiles` and `branches` if missing. All with `tenant_id`, UUID v7 keys, UTC timestamps,
`created_by`/`updated_by`. The migration is additive; the initializer backs up the database first (already
built in Sprint 01). No PostgreSQL changes this sprint.

### Affected projects

Domain (identity entities and rules), Application (use cases, authorization, approval, session,
enrolment, abstractions), Contracts (enrolment/token DTOs), Infrastructure (credential hasher, device API
client, token handler), Infrastructure.Sqlite (configs, repositories, migration), Infrastructure.Postgres
(identity tables, migration, stores), Cloud.Api (enrol/token endpoints, JWT auth, rate limits, admin CLI,
authenticated push), App (pages, view models, inactivity tracking, platform device key stores), tests.
Admin portal is not touched.

**New NuGet packages** (both Microsoft, 10.0.x line):
- `Microsoft.Extensions.Identity.Core` in `UniversalPOS.Infrastructure`, for `PasswordHasher<T>` (the PBKDF2
  hasher named in `docs/SECURITY.md`).
- `Microsoft.AspNetCore.Authentication.JwtBearer` in `UniversalPOS.Cloud.Api`, to validate device access
  tokens (already listed as "later" in `docs/SPRINT-01.md`).

Token creation uses `System.IdentityModel.Tokens.Jwt`/`Microsoft.IdentityModel.JsonWebTokens`, which comes
with JwtBearer. Rate limiting, ECDSA and the CLI need nothing extra.

## Tasks

- [x] 1. **Domain — identity.** `User` (username rules: 3–32 chars, letters/digits/`.`/`_`, case-insensitive
        unique per tenant; display name; status; failed-attempt counter and lock with methods
        `RecordFailedSignIn(maxAttempts, now)`, `RecordSuccessfulSignIn(now)`, `Unlock(by, now)`,
        `Disable`/`Enable`), `Role` (system flag; system roles can't be renamed or disabled),
        `RolePermission`, `UserRole`, `UserBranch`, `Permission` catalogue (keys + description + whether
        approvable), `SecuritySettings` value object with range validation. Rules: a user must have access to
        at least one branch; the last active Owner can't be disabled, demoted or locked out without the owner
        password path. Unit tests for every rule.
- [x] 2. **Application — abstractions.** `ICredentialHasher` (hash/verify, needs-rehash), `ICurrentSession`,
        `IAuthorizationService`, `IApprovalService`, `ISecuritySettingsProvider`, repositories for users,
        roles and settings; `ForbiddenException`, `ApprovalRequiredException` (carries the permission key so
        the UI can ask for a manager).
- [x] 3. **Application — sign-in and lock.** Use cases `SignInWithPin`, `SignInWithPassword`, `SignOut`,
        `LockSession` (auto-lock), `ResumeSession`, `UnlockUser`. Same error message for unknown user and
        wrong PIN; constant-time verify through the hasher; failed attempts, lockout and audit written in one
        unit of work. Tests with fakes: 5th wrong PIN locks, success resets the counter, locked user can't
        sign in even with the right PIN, unlock needs permission, disabled user can't sign in.
- [x] 4. **Application — authorization and approval.** `AuthorizationService` (permission × active branch,
        Owner = all), `ApprovalService` (verify approver PIN, approver ≠ requester, approver has the
        permission at the branch, single use, expiry from settings). Tests: denied command writes nothing
        but the audit entry; an approval can't be reused or used for another permission; an expired approval
        is rejected; approval by a locked or disabled manager is rejected.
- [x] 5. **Application — management use cases** (each checks its permission, writes outbox + audit in the
        same unit of work): `CreateUser`, `UpdateUser`, `SetUserPin`, `SetUserPassword`, `DisableUser`,
        `EnableUser`, `AssignUserRoles`, `SetUserBranches`, `CreateRole`, `UpdateRolePermissions`,
        `DisableRole`, `UpdateBusinessProfile`, `CreateBranch`, `UpdateBranch`, `CloseBranch` (only if no
        device is assigned to it), `UpdateSecuritySettings`, `ListAuditLog` (`audit.view`). Users may change
        their own PIN/password after re-entering the current one.
- [x] 6. **Application — first run.** Extend `CreateLocalBusiness` to also create the Owner user (username,
        display name, PIN, password), seed the system roles and permissions and default security settings, all
        in the existing single unit of work. New `CreateOwnerAccount` for devices that already have a business
        and no users (Sprint 01 installs). Tests for both paths, including that a second owner can't be created
        this way once users exist.
- [x] 7. **Infrastructure.** `IdentityCredentialHasher` wrapping `PasswordHasher<T>` (current PBKDF2 settings,
        rehash on verify when parameters change). Tests: hash never equals input, verify works, two hashes of
        the same PIN differ.
- [x] 8. **Infrastructure.Sqlite.** Entity configurations, repositories, unique indexes (tenant + username,
        tenant + role code, tenant + branch code), migration `S2_Identity`. Integration tests: migrating a
        Sprint 01 database keeps business, branch, device and outbox rows; user + outbox + audit are atomic
        (forced failure writes none); lockout state survives reopening the database; no plain PIN appears in
        any table or outbox payload (scan the file contents after decrypting).
- [x] 9. **App — screens** (MVVM, no logic in code-behind, laid out for 800 × 1280 portrait and usable on
        the Windows window):
        - First-run "Start offline" gains an Owner section (username, display name, PIN + confirm, password +
          confirm).
        - **Create owner account** page for existing installs.
        - **Sign-in**: tiles of active users for the branch (or a username field, setting), numeric PIN pad,
          "Use password" link, clear lockout message.
        - **Lock screen** (auto-lock): shows who is signed in; resume with PIN or "Switch user".
        - **Manager approval** dialog (username + PIN) reused by every protected action.
        - **Users** (list, add, edit, roles per branch, reset PIN, disable/enable, unlock), **Roles**
          (permissions checklist), **Business & branches**, **Security settings**, **Audit log** viewer
          (read-only, filter by user/action/date).
        - Home shows the signed-in user and active branch, with Sign out.
- [x] 10. **App — inactivity.** An `IInactivityMonitor` fed by platform input hooks (Android
        `Activity.DispatchTouchEvent`/`DispatchKeyEvent`, Windows pointer/key events) and app lifecycle
        (resume after the timeout locks). The keyboard-wedge scanner counts as activity.
- [x] 11. **Contracts.** `EnrolDeviceRequest/Response`, `TokenNonceResponse`, `RefreshTokenRequest`,
        `TokenResponse`, `BusinessSnapshotDto`; problem types `device_revoked`, `code_invalid`,
        `code_expired`, `token_reuse`.
- [x] 12. **Infrastructure.Postgres — identity.** Entities and configurations for the four `identity`
        tables, stores behind Application abstractions (`IActivationCodeStore`, `IDeviceCredentialStore`,
        `IRefreshTokenStore`), migration `S2_DeviceIdentity`. Testcontainers test applies migrations.
- [x] 13. **Application — cloud use cases.** `CreateActivationCode`, `EnrolDevice` (both kinds),
        `IssueTokenNonce`, `RefreshDeviceToken` (rotation + reuse detection), `RevokeDevice`, `ListDevices`.
        Behind `IAccessTokenIssuer`, `ISignatureVerifier`. Unit tests: used/expired/wrong-kind code rejected;
        bad signature rejected; tenant/branch id owned by another account rejected; reuse of a rotated
        refresh token revokes the family; revoked device can't refresh.
- [x] 14. **Cloud.Api.** `DevicesController` (`enrol`, `token/nonce`, `token`, `me`), ES256 key loading from
        configuration (`Auth:DeviceTokens:SigningKey` as PEM via user-secrets/env; the API refuses to start
        without it outside tests), JwtBearer setup, `[Authorize]` on `SyncController` with tenant/branch/device
        from claims, rate-limiter policies, ProblemDetails for the new errors, and the `admin` CLI verbs
        (`activation-code create`, `device list`, `device revoke`) that run against the same DbContext and
        exit without starting the web host. API tests (WebApplicationFactory + Testcontainers): full
        enrol → push → refresh → revoke → refused flow; push without/with expired token → 401; token for
        device A can't push as device B; same push batch twice still idempotent; rate limit returns 429.
- [x] 15. **Infrastructure (device side).** `CloudDeviceClient` (enrol, nonce, refresh), `DeviceTokenHandler`
        (adds bearer, refreshes once on 401, surfaces `device_revoked`), `IDeviceCredentialVault` over
        `SecureStorage`. Application use cases on the device: `LinkBusinessToAccount` (link-business),
        `JoinAccountAtFirstRun` (join-branch: stores the snapshot as local tenant/profile/branch/device rows
        with outbox events, then the admin-user step), `GetCloudLinkStatus`, `HandleDeviceRevoked` (records
        revoked_at, audit, read-only after grace). Tests with a fake server and an in-memory key store.
- [x] 16. **App — device key stores and screens.** `AndroidKeystoreDeviceKeyStore` (P-256, non-exportable,
        `SHA256withECDSA`) and `WindowsCngDeviceKeyStore`; first-run **Link to account** page (code + device
        name → snapshot shown → create admin user); Settings → **Cloud account** (link with code, linked
        status, last token refresh, "Device revoked" banner). Home shows "Linked" / "Not linked".
- [x] 17. **Docs for running it.** `docs/DEVELOPMENT.md`: generating the dev ES256 key into user-secrets,
        using the admin CLI to create a code, linking the Windows app to the local API.
- [x] 18. **Tests and build.** All new rules covered by unit tests; integration and API tests as above.
        `dotnet build` of the whole solution with 0 warnings / 0 errors (warnings as errors stay on); CI
        green (CodeQL removed: no paid tools).
- [ ] 19. **Run on the owner's PC.** Upgrade the existing Windows install (keeps the business, asks for the
        owner account), then walk through: create a cashier and a manager, sign in as cashier, 5 wrong PINs →
        locked, manager unlocks, cashier opens Security settings → manager approval → change saved and
        audited, idle 5 min → lock screen. Then with the local Cloud API + Docker PostgreSQL: create a
        link-business code with the CLI, link the Windows app, see "Linked", revoke it with the CLI, see the
        banner; local data still there.
- [ ] 20. **Z108 (next branch visit, also closes the Sprint 01 deferred checks).** Install over the
        existing build with `adb install -r` or USB stick, confirm data kept and the owner-account step,
        PIN pad usable at 800 × 1280, auto-lock works with the scanner as input, and (if the PC's API is
        reachable on the LAN) join the Z108 to the linked business with a join-branch code.
- [x] 21. Update `docs/` (`DATABASE.md` S2 marks, `SECURITY.md` §3 with the final token details,
        `ARCHITECTURE.md` §5 endpoints, `CHANGELOG.md` entry marked minor), list files changed.

## Acceptance criteria (all must pass before Sprint 03)

- `dotnet build` of the whole solution: 0 warnings, 0 errors; all tests pass; CI green (no CodeQL: the owner
  chose no paid tools).
- A fresh "Start offline" creates the business, first branch, device **and** Owner user in one
  transaction (proven by test), with outbox events for each record.
- A device upgraded from Sprint 01 keeps its business, branch, device and outbox rows and asks for an
  owner account before Home (proven by migration test and on the Windows PC).
- Nothing can be done without signing in; every management command is rejected for a user without the
  permission, even when called directly, not through the UI (proven by tests).
- 5 wrong PINs (configurable) lock the user; the lock survives an app restart; only a user with
  `security.unlock_user` (or the owner password path) unlocks (proven by tests).
- Auto-lock after the configured idle time on Windows (and on the Z108 when visited).
- Manager approval is single-use, expires, can't be self-approved and is audited with both user IDs
  (proven by tests).
- PINs and passwords exist only as PBKDF2 hashes; none appear in plain text in the database, outbox
  payloads or logs (proven by test).
- Audit log has entries for every action listed in the design table and its chain still verifies.
- Everything above works with the network disconnected.
- An offline business links to a new cloud account with a one-time code; the code can't be used twice or
  after it expires (proven by tests).
- A second device joins an existing branch with a join-branch code and gets the business snapshot (proven
  by test; on the Z108 when visited).
- The device private key is never sent or stored outside the platform key store; enrolment and refresh
  fail without a valid signature (proven by tests).
- Access tokens last ≤ 15 minutes; refresh tokens rotate on every use and reuse revokes the family (proven
  by tests).
- `POST /api/sync/push` refuses missing, expired or revoked credentials and a `DeviceId` that differs from
  the token; tenant and branch come from the token only (proven by API tests).
- A revoked device keeps its local data, shows the revoked state and becomes read-only after the grace
  period (proven by tests).
- No signing key, activation code or token is in the repo, in logs or in SQLite.
- Nothing in the app prints or displays the word "Invoice".

## Open questions for the owner

1. **Signing in on other devices of the same account.** For a cashier to use any terminal, their PIN hash
   has to reach the other devices through the cloud. A 6-digit PIN hash is easy to brute-force if the cloud
   database ever leaks. Proposal for Phase 7: replicate credential hashes only encrypted with a per-tenant
   key that devices receive at enrolment, and require longer PINs or a password for Manager and above. Until
   then each device has its own users (a joined device creates its own admin user).
2. **Sign-in screen style**: user tiles (faster, shows names to anyone at the counter) or username + PIN
   (more private). Default: tiles, switchable in Security settings.
3. **Manager card** (`docs/SECURITY.md` mentions "PIN or card"): does the store use staff RFID/magstripe
   cards? Default: PIN only; card can be added once the Z108 reader (if any) and SDK are known.
4. Confirm the defaults: lockout after 5 attempts, auto-lock after 5 minutes, approval valid 2 minutes,
   activation code valid 24 hours, access token 10 minutes, refresh token 30 days, read-only 24 hours after
   revocation.
5. **Creating activation codes from the command line** until the portal has login and MFA in Phase 8. OK,
   or do you want a portal page earlier (it would need portal login brought forward)?
