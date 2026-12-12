# Sprint 02 — Local identity and access control

Goal: every action on the device is done by a **signed-in user with a role**. The owner account is created
during "Start offline", cashiers sign in with a PIN, the app locks itself after inactivity or too many
wrong PINs, permissions are enforced in the Application layer, and protected actions ask for a
**manager's approval**. The owner can edit the business profile, branches, users, roles and security
settings. All of it works with **no internet**.

This is the first half of roadmap **Phase 2** (`docs/ARCHITECTURE.md` §8) and the "Phase 2" line of
`docs/SECURITY.md` §9. The cloud half (one-time activation codes, device enrolment with a Keystore key
pair, short-lived device-bound tokens, "Link to account") is planned as **Sprint 03**, because it needs
cloud identity tables and endpoints that are easier to build and test on top of a finished local model.

**Not in this sprint:** products, prices, stock, sales, payments, receipts, cash sessions, invoices, sync
processing on the server, the Admin portal beyond its shell, Android Lock Task (kiosk) mode, store-local
Wi-Fi sync.

## Status

Draft — waiting for the owner's approval. Starts after Sprint 01 (PR #1) is accepted; the Z108 checks
deferred from Sprint 01 (see `docs/SPRINT-01.md`) are re-checked on the device at the end of this sprint.

## Design summary

| Topic | Decision |
|---|---|
| Users | Account-wide (`tenant_id`), access per branch through `user_branches`. Username unique per tenant. Status Active / Disabled. A user is never deleted, only disabled (audit and future sales reference them) |
| Credentials | **PIN** (≥ 6 digits) for quick sign-in on the POS; **password** (≥ 10 chars) required for Owner and Admin, optional for others. Hashed with ASP.NET Core Identity `PasswordHasher<T>` (PBKDF2) behind an `ICredentialHasher` abstraction. Plain PINs/passwords are never stored or logged |
| Roles | Seeded system roles **Owner**, **Admin**, **Manager**, **Cashier**. Owner always has every permission and can't be edited or removed from the last owner. Other roles' permission sets are editable data. Custom roles: create/rename/disable |
| Permissions | A fixed catalogue of permission keys in code (`users.manage`, `roles.manage`, `branches.manage`, `business.edit`, `settings.edit`, `security.unlock_user`, `audit.view`, …); later sprints add `sales.void`, `sales.refund`, `price.override`, `discount.large`, `receipt.reprint`, `drawer.open_no_sale`, `day.end`. Which role has which key is data |
| Enforcement | Every command handler calls `IAuthorizationService.EnsureAsync(permission)` against the signed-in user and the **active branch**; denial throws `ForbiddenException` and writes an audit entry. Hiding buttons in the UI is a convenience only |
| Manager approval | When the signed-in user lacks a permission that is marked *approvable*, the UI asks for a manager's username + PIN. The Application layer verifies the approver has the permission at the active branch and issues a **single-use, short-lived approval** (permission, approver, requester, expiry 2 min) that the command consumes. Audited with both user IDs. In this sprint it protects settings and user management; later sprints reuse it for voids, refunds, reprints, etc. |
| Lockout | Failed sign-ins counted per user in the database (survives restart). After **5** (configurable) the user is locked until a user with `security.unlock_user` unlocks them. The counter resets on success. Owner lockout: unlock with the owner password instead of a PIN |
| Auto-lock | After **5 min** (configurable) without touch/keyboard input the app shows the lock screen; the same user resumes with their PIN or another user signs in (switching user signs out the first). Auto-lock also on app resume from background beyond the timeout |
| Security settings | `business_settings` rows, versioned and effective-dated like other configuration: lockout attempts (3–10), auto-lock minutes (1–30), minimum PIN length (6–12; never below 6), approval expiry. Changing them needs `settings.edit` and is audited with old/new values |
| Session | `ICurrentSession` (user, active branch, device, signed-in at) held in memory only; nothing about the session is written to `SecureStorage` in this sprint. App restart → sign-in screen |
| Existing installs | A device that ran Sprint 01 already has a business but no users. After the migration the app opens **"Create owner account"** before anything else; the business data and outbox rows are kept |
| Audit | Hash-chained `audit_logs` entries for: sign-in, sign-out, failed sign-in, lockout, unlock, auto-lock, user created/changed/disabled, PIN/password changed (no values), role and permission changes, branch and business edits, settings changes, approval granted/denied, permission denied |
| Sync | Users, roles, role permissions, user branches, branches, business profile and settings are **master data**: each change writes an outbox event in the same transaction with a `row_version`. **Credential hashes are not put in outbox payloads in this sprint** (see open question 1) |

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
abstractions), Infrastructure (credential hasher), Infrastructure.Sqlite (configs, repositories,
migration), App (pages, view models, inactivity tracking), tests. Cloud.Api, Infrastructure.Postgres and
Admin are not touched.

**New NuGet package:** `Microsoft.Extensions.Identity.Core` 10.0.x in `UniversalPOS.Infrastructure`, for
`PasswordHasher<T>` (the PBKDF2 hasher named in `docs/SECURITY.md`). No other new packages.

## Tasks

- [ ] 1. **Domain — identity.** `User` (username rules: 3–32 chars, letters/digits/`.`/`_`, case-insensitive
        unique per tenant; display name; status; failed-attempt counter and lock with methods
        `RecordFailedSignIn(maxAttempts, now)`, `RecordSuccessfulSignIn(now)`, `Unlock(by, now)`,
        `Disable`/`Enable`), `Role` (system flag; system roles can't be renamed or disabled),
        `RolePermission`, `UserRole`, `UserBranch`, `Permission` catalogue (keys + description + whether
        approvable), `SecuritySettings` value object with range validation. Rules: a user must have access to
        at least one branch; the last active Owner can't be disabled, demoted or locked out without the owner
        password path. Unit tests for every rule.
- [ ] 2. **Application — abstractions.** `ICredentialHasher` (hash/verify, needs-rehash), `ICurrentSession`,
        `IAuthorizationService`, `IApprovalService`, `ISecuritySettingsProvider`, repositories for users,
        roles and settings; `ForbiddenException`, `ApprovalRequiredException` (carries the permission key so
        the UI can ask for a manager).
- [ ] 3. **Application — sign-in and lock.** Use cases `SignInWithPin`, `SignInWithPassword`, `SignOut`,
        `LockSession` (auto-lock), `ResumeSession`, `UnlockUser`. Same error message for unknown user and
        wrong PIN; constant-time verify through the hasher; failed attempts, lockout and audit written in one
        unit of work. Tests with fakes: 5th wrong PIN locks, success resets the counter, locked user can't
        sign in even with the right PIN, unlock needs permission, disabled user can't sign in.
- [ ] 4. **Application — authorization and approval.** `AuthorizationService` (permission × active branch,
        Owner = all), `ApprovalService` (verify approver PIN, approver ≠ requester, approver has the
        permission at the branch, single use, expiry from settings). Tests: denied command writes nothing
        but the audit entry; an approval can't be reused or used for another permission; an expired approval
        is rejected; approval by a locked or disabled manager is rejected.
- [ ] 5. **Application — management use cases** (each checks its permission, writes outbox + audit in the
        same unit of work): `CreateUser`, `UpdateUser`, `SetUserPin`, `SetUserPassword`, `DisableUser`,
        `EnableUser`, `AssignUserRoles`, `SetUserBranches`, `CreateRole`, `UpdateRolePermissions`,
        `DisableRole`, `UpdateBusinessProfile`, `CreateBranch`, `UpdateBranch`, `CloseBranch` (only if no
        device is assigned to it), `UpdateSecuritySettings`, `ListAuditLog` (`audit.view`). Users may change
        their own PIN/password after re-entering the current one.
- [ ] 6. **Application — first run.** Extend `CreateLocalBusiness` to also create the Owner user (username,
        display name, PIN, password), seed the system roles and permissions and default security settings, all
        in the existing single unit of work. New `CreateOwnerAccount` for devices that already have a business
        and no users (Sprint 01 installs). Tests for both paths, including that a second owner can't be created
        this way once users exist.
- [ ] 7. **Infrastructure.** `IdentityCredentialHasher` wrapping `PasswordHasher<T>` (current PBKDF2 settings,
        rehash on verify when parameters change). Tests: hash never equals input, verify works, two hashes of
        the same PIN differ.
- [ ] 8. **Infrastructure.Sqlite.** Entity configurations, repositories, unique indexes (tenant + username,
        tenant + role code, tenant + branch code), migration `S2_Identity`. Integration tests: migrating a
        Sprint 01 database keeps business, branch, device and outbox rows; user + outbox + audit are atomic
        (forced failure writes none); lockout state survives reopening the database; no plain PIN appears in
        any table or outbox payload (scan the file contents after decrypting).
- [ ] 9. **App — screens** (MVVM, no logic in code-behind, laid out for 800 × 1280 portrait and usable on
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
- [ ] 10. **App — inactivity.** An `IInactivityMonitor` fed by platform input hooks (Android
        `Activity.DispatchTouchEvent`/`DispatchKeyEvent`, Windows pointer/key events) and app lifecycle
        (resume after the timeout locks). The keyboard-wedge scanner counts as activity.
- [ ] 11. **Tests and build.** All new rules covered by unit tests; integration tests as above.
        `dotnet build` of the whole solution with 0 warnings / 0 errors (warnings as errors stay on); CI
        green (CodeQL as decided by the owner).
- [ ] 12. **Run on the owner's PC.** Upgrade the existing Windows install (keeps the business, asks for the
        owner account), then walk through: create a cashier and a manager, sign in as cashier, 5 wrong PINs →
        locked, manager unlocks, cashier opens Security settings → manager approval → change saved and
        audited, idle 5 min → lock screen.
- [ ] 13. **Z108 (next branch visit, also closes the Sprint 01 deferred checks).** Install over the
        existing build with `adb install -r` or USB stick, confirm data kept and the owner-account step,
        PIN pad usable at 800 × 1280, auto-lock works with the scanner as input.
- [ ] 14. Update `docs/` (`DATABASE.md` S2 marks, `SECURITY.md` if anything changed, `CHANGELOG.md` entry
        marked minor), list files changed.

## Acceptance criteria (all must pass before Sprint 03)

- `dotnet build` of the whole solution: 0 warnings, 0 errors; all tests pass; CI green (CodeQL per the
  owner's decision).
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
- Works with the network disconnected.
- Nothing in the app prints or displays the word "Invoice".

## Open questions for the owner

1. **Signing in on other devices of the same account.** For a cashier to use any terminal, their PIN hash
   has to reach the other devices through the cloud. A 6-digit PIN hash is easy to brute-force if the cloud
   database ever leaks. Proposal for Sprint 03: replicate credential hashes only encrypted with a per-tenant
   key that devices receive at enrolment, and require longer PINs or a password for Manager and above. Until
   then each device has its own users.
2. **Sign-in screen style**: user tiles (faster, shows names to anyone at the counter) or username + PIN
   (more private). Default: tiles, switchable in Security settings.
3. **Manager card** (`docs/SECURITY.md` mentions "PIN or card"): does the store use staff RFID/magstripe
   cards? Default: PIN only; card can be added once the Z108 reader (if any) and SDK are known.
4. Confirm the defaults: lockout after 5 attempts, auto-lock after 5 minutes, approval valid 2 minutes.
