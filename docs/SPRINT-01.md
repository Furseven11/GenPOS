# Sprint 01 — Foundation

Goal: a buildable solution where the MAUI app opens on Windows and an Android emulator/device, writes to
SQLite (including the outbox), and the Cloud API talks to PostgreSQL. **No sales, inventory, accounting
or payroll features yet.**

## Status (Dec 12, 2026)

Tasks 2–12 and 14 were built in a Claude Code cloud session and pushed as a draft PR. Verified there:
`dotnet build UniversalPOS.CI.slnf` 0 warnings / 0 errors, 65 tests passing (domain, application, SQLite
integration incl. encryption + audit-chain tamper tests, PostgreSQL via Testcontainers, API idempotency).
The MAUI app (task 10) could not be compiled in the cloud (no MAUI workload); the CI `app` job on
windows-latest builds it for Android and Windows. **Still to do on the owner's PC + Z108:** task 0 (device
smoke test), task 1 (prerequisites), task 13 (run on the Z108, release-signed APK from USB stick, upgrade
keeps data). See `docs/DEVELOPMENT.md` for the local setup.

**Windows verified on the owner's PC (Dec 12, 2026):** app opens, "Start offline" completes, Home shows 4 pending
changes and "Online — cloud API reachable" against the local Cloud API + Docker PostgreSQL. The keyboard-wedge
scanner path was checked on the PC by typing a code (the app read it as a scan).

**Closed by the owner (Dec 12, 2026):** Sprint 01 is accepted on the Windows PC and work moves to Sprint 02.
The Z108 is at another branch, so the device checks below are **deferred** to the next branch visit and are
repeated as Sprint 02 task 20. CodeQL was dropped: the owner chose no paid tools (see `docs/SECURITY.md` §7).

### Deferred / open

| Item | From | Status |
|---|---|---|
| Z108 smoke test: `adb devices`, Android version, RAM/storage | task 0 | deferred to next branch visit |
| Z108 scanner hardware: does the scan button type into a field (keyboard mode)? | task 0 | deferred (keyboard-wedge path verified on PC only) |
| Printer paper width (58/80 mm), cash drawer on RJ12 | task 0 | deferred |
| Android app runs on the Z108, layout at 800 × 1280 | task 13 | deferred (debug APK already built) |
| Release-signed APK installs from USB stick; newer build over it keeps data | task 13, acceptance | deferred |
| CodeQL workflow (needs paid code scanning on the private repo) | task 12 | removed: no paid tools (owner, Dec 12) |

## Prerequisites (owner's machine — verify, don't assume)

- Visual Studio 2026 with workloads: .NET MAUI, ASP.NET and web, .NET desktop; Android SDK + emulator.
- `dotnet --list-sdks` shows a .NET 10 SDK; `dotnet workload list` shows `maui` (else `dotnet workload install maui`).
- PostgreSQL running locally (native or Docker) with a dev database `universalpos_dev`.
- Git configured, repo cloned, `gh` optional.

## Tasks

- [ ] 0. *(deferred — see above)* **Device smoke test (before any UniversalPOS code).** With the owner: confirm USB debugging is
        on and `adb devices` shows the Z108 as `device`; create a throwaway default .NET MAUI app outside
        the repo, run it on the Z108, and confirm it opens. Then help the owner run the scanner test
        (focus a text field, press the scan button on a barcode) and record in `docs/HARDWARE-Z108.md`:
        Android version, RAM/storage (`adb shell getprop ro.build.version.release`,
        `adb shell cat /proc/meminfo`), whether sideloading works, whether the scanner types into the
        field (keyboard mode), and printer paper width. Delete the throwaway app afterwards.
- [x] 1. Verify prerequisites above; report versions. Stop and tell the owner if anything is missing.
- [x] 2. Root files: `global.json` (pin installed 10.0.x SDK, `rollForward: latestFeature`),
        `Directory.Build.props` (Nullable, ImplicitUsings, LangVersion latest, AnalysisLevel latest,
        TreatWarningsAsErrors — may be false during this sprint only), `Directory.Packages.props`
        (CPM on), `.editorconfig`, `.gitignore` (VisualStudio template + `*.db`, `appsettings.*.local.json`).
- [x] 3. Create the solution and projects (commands below), add to solution, set references per
        `docs/ARCHITECTURE.md` §2.
- [x] 4. Domain: base `Entity` (Guid v7 id), `ITenantOwned`, `IBranchOwned`, value objects `Money`
        and `Quantity` (decimal, 4 dp), entities `Tenant`, `BusinessProfile`, `Branch`, `Device`.
        Unit tests for invariants (codes required, branch belongs to one tenant, Money rounding).
- [x] 5. Application: abstractions `IClock`, `IIdGenerator`, `IUnitOfWork`, repository interfaces,
        `IOutboxWriter`, `ISyncService` (stub), `IBarcodeScannerService`, `IReceiptPrinterService`;
        one use case `CreateLocalBusiness` (tenant + profile + first branch + device + outbox events in one
        unit of work). Tests with fakes.
- [x] 6. Contracts: `SyncEventDto`, `PushBatchRequest/Response`, `PullResponse`, `HealthResponse`.
- [x] 7. Infrastructure.Sqlite: `LocalDbContext` (snake_case, Money/Quantity → scaled long converters,
        foreign keys + WAL pragmas), **SQLCipher encryption** with a random per-device key from an
        `ILocalKeyStore` abstraction (MAUI `SecureStorage` in the app, in-memory in tests), an
        `audit_logs` table with `prev_hash`/`hash` and an `IAuditLog` writer that chains entries, entity configs for S1 tables in `docs/DATABASE.md`, `OutboxWriter`
        that enlists in the same transaction, initial migration, `DatabaseInitializer` (backup file then
        `Migrate()`). Integration test: creating a local business writes business rows **and** outbox rows
        atomically; a forced failure writes neither.
- [x] 8. Infrastructure.Postgres: `CloudDbContext` (schemas `platform`, `organization`, `identity`,
        `sync`), configs for tenants, business_profiles, branches, devices, sync_inbox, composite tenant
        keys, initial migration. Testcontainers integration test applies migrations.
- [x] 9. Cloud.Api: DI, Serilog, OpenAPI, ProblemDetails, health endpoint `GET /api/health` checking
        PostgreSQL, connection string from user-secrets/env (`ConnectionStrings__Cloud`), stub
        `POST /api/sync/push` that stores events idempotently in `sync_inbox` (no processing yet).
        API test: same batch twice → one inbox row per event.
- [x] 10. App (MAUI): `ApplicationId` = `com.universalpos.app`, `ApplicationTitle` = UniversalPOS,
        `ApplicationDisplayVersion` 0.1.0, `ApplicationVersion` 1; `android:allowBackup="false"` plus
        data-extraction rules excluding the database; release config non-debuggable with trimming; release signing reads keystore path and
        passwords from environment variables/user-secrets (see CLAUDE.md §4), never from the repo;
        targets `net10.0-android` and `net10.0-windows10.0.19041.0`; MVVM toolkit + DI in
        `MauiProgram`; SQLite file in `FileSystem.AppDataDirectory`; initializer runs at startup;
        Shell with a **First-run** page ("Start offline" → runs `CreateLocalBusiness`; "Link to account"
        → placeholder) and a **Home** page showing business/branch name, pending outbox count, and an
        API reachability indicator (calls `/api/health`). `ApiBaseUrl` comes from configuration: Debug = the
        owner's PC on the LAN (git-ignored local settings), Release = `https://pos.fourseventechnology.com/`.
        Android network security config allows cleartext only in Debug and only to the dev host. Stub hardware services
        registered per platform (keyboard-wedge scanner, no-op printer that logs).
- [x] 11. Admin (Blazor): empty shell page that calls `/api/health`. Nothing more.
- [x] 12. `.github/workflows/ci.yml`: on push/PR — ubuntu job builds and tests non-MAUI projects and runs
        `dotnet list package --vulnerable --include-transitive` (fail on high/critical); windows job
        installs the `maui` workload and builds the App for Android and Windows. Actions pinned to commit
        SHAs, minimal `permissions:`. Add `.github/dependabot.yml` (nuget + github-actions). ~~CodeQL workflow~~
        deferred: no paid tools (CodeQL/secret scanning are paid on private repos). Remind the owner to
        enable branch protection on `main` in the repo settings.
- [ ] 13. *(Windows done; Z108 deferred)* Build and run: Windows app opens; Android app opens **on the owner's ZCS Z108 over USB
        debugging** (emulator only if the device isn't connected); layout usable at 800 × 1280 portrait; both can "Start offline"
        and show pending outbox count > 0; Cloud API health returns OK against local PostgreSQL.
- [x] 14. Update `docs/` with anything that changed; list all files created.
- [x] 15. Commit the working foundation in logical commits. Ask the owner before pushing.

## Commands (PowerShell, from repo root)

```powershell
dotnet new sln -n UniversalPOS        # .NET 10 creates UniversalPOS.slnx

dotnet new classlib -n UniversalPOS.Domain                  -o src/Core/UniversalPOS.Domain
dotnet new classlib -n UniversalPOS.Application             -o src/Core/UniversalPOS.Application
dotnet new classlib -n UniversalPOS.Contracts               -o src/Core/UniversalPOS.Contracts
dotnet new classlib -n UniversalPOS.Infrastructure          -o src/Infrastructure/UniversalPOS.Infrastructure
dotnet new classlib -n UniversalPOS.Infrastructure.Sqlite   -o src/Infrastructure/UniversalPOS.Infrastructure.Sqlite
dotnet new classlib -n UniversalPOS.Infrastructure.Postgres -o src/Infrastructure/UniversalPOS.Infrastructure.Postgres
dotnet new maui     -n UniversalPOS.App                     -o src/Clients/UniversalPOS.App
dotnet new blazor   -n UniversalPOS.Admin                   -o src/Clients/UniversalPOS.Admin
dotnet new webapi   -n UniversalPOS.Cloud.Api               -o src/Servers/UniversalPOS.Cloud.Api --use-controllers

dotnet new xunit -n UniversalPOS.Domain.Tests         -o tests/UniversalPOS.Domain.Tests
dotnet new xunit -n UniversalPOS.Application.Tests    -o tests/UniversalPOS.Application.Tests
dotnet new xunit -n UniversalPOS.Infrastructure.Tests -o tests/UniversalPOS.Infrastructure.Tests
dotnet new xunit -n UniversalPOS.Api.Tests            -o tests/UniversalPOS.Api.Tests

# PowerShell does not expand ** recursively for dotnet; add every project explicitly:
Get-ChildItem -Recurse -Filter *.csproj src, tests | ForEach-Object { dotnet sln add $_.FullName }
```

The MAUI template targets iOS and macCatalyst too; remove those from `<TargetFrameworks>` and delete
their `Platforms/` folders.

## Starting packages (add to `Directory.Packages.props` with current stable versions)

App: CommunityToolkit.Mvvm, CommunityToolkit.Maui, Microsoft.EntityFrameworkCore.Sqlite,
Microsoft.Extensions.Logging.Debug, Microsoft.Extensions.Http.Resilience.
Sqlite/Postgres infra: Microsoft.EntityFrameworkCore.Design (tools only), Npgsql.EntityFrameworkCore.PostgreSQL,
EFCore.NamingConventions.
Cloud.Api: Microsoft.AspNetCore.OpenApi, Serilog.AspNetCore, FluentValidation (later:
Microsoft.AspNetCore.Authentication.JwtBearer, Identity).
Tests: xunit, Microsoft.NET.Test.Sdk, FluentAssertions or Shouldly (check license), Testcontainers.PostgreSql,
Microsoft.AspNetCore.Mvc.Testing.
Later phases: Polly, ZXing.Net.MAUI, QuestPDF (review its commercial licence first).

## Acceptance criteria (all must pass before Sprint 02)

- `dotnet build` of the whole solution: 0 errors.
- All tests pass.
- Windows app and Android app open and complete "Start offline"; the Android app runs on the Z108.
- A release-signed APK installs on the Z108 from a USB stick, and installing a newer build over it keeps
  the local data (business name and outbox count still there).
- SQLite business rows and outbox rows are written atomically (proven by test).
- Cloud API `/api/health` OK against PostgreSQL; duplicate push batch is idempotent (proven by test).
- No credentials or connection strings with passwords in the repo.
- The SQLite file copied off the device (or from the Windows app folder) cannot be opened without the key
  (proven by test); audit-log chain verification detects a modified entry (proven by test).
- Nothing in the app prints or displays the word "Invoice" yet.
- CI workflow is green.
