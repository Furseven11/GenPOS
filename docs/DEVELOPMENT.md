# UniversalPOS — Local development (owner's Windows PC)

Everything below runs on the PC and the Z108. Nothing touches the VPS or DNS.

## 1. Prerequisites

- Visual Studio 2026 with **.NET MAUI**, **ASP.NET and web development**, **.NET desktop** workloads.
- `dotnet --list-sdks` shows a 10.0.1xx SDK (`global.json` pins `10.0.100` with `rollForward: latestFeature`).
- `dotnet workload list` shows `maui` (else `dotnet workload install maui`).
- Docker Desktop (for PostgreSQL and for the Testcontainers tests), or a native PostgreSQL 17.
- `dotnet tool restore` installs `dotnet-ef` 10.0.16 from `dotnet-tools.json`.

## 2. PostgreSQL for the Cloud API

```powershell
docker run -d --name upos-pg -e POSTGRES_PASSWORD=<choose-one> -e POSTGRES_DB=universalpos_dev -p 5432:5432 postgres:17-alpine
cd src/Servers/UniversalPOS.Cloud.Api
dotnet user-secrets set "ConnectionStrings:Cloud" "Host=localhost;Database=universalpos_dev;Username=postgres;Password=<choose-one>"
```

The password lives only in user-secrets (`%APPDATA%\Microsoft\UserSecrets\universalpos-cloud-api`), never in the repo.
In Development the API applies migrations at startup (`Database:ApplyMigrationsOnStartup`).

## 3. Run the Cloud API

```powershell
dotnet run --project src/Servers/UniversalPOS.Cloud.Api                         # http://localhost:5080
dotnet run --project src/Servers/UniversalPOS.Cloud.Api --launch-profile "lan (for the Z108)"   # http://0.0.0.0:5080
```

Check: `curl http://localhost:5080/api/health` → `{"status":"Healthy","database":"OK",...}`.
OpenAPI document (Development only): `http://localhost:5080/openapi/v1.json`.
Windows Firewall must allow inbound TCP 5080 on the private network for the Z108 to reach it.

## 4. Point the app at your PC (Debug only)

1. Copy `src/Clients/UniversalPOS.App/appsettings.local.json.example` to `appsettings.local.json` (git-ignored) and
   put your PC's LAN IP in `ApiBaseUrl`, e.g. `http://192.168.1.10:5080/`.
2. Add the same IP to `Platforms/Android/Resources/xml/network_security_config_debug.xml`.
   Release builds ignore both and use `https://pos.fourseventechnology.com/` with HTTPS only.

## 5. Run the app

- Windows: pick *Windows Machine*, F5 (or `dotnet build src/Clients/UniversalPOS.App -t:Run -f net10.0-windows10.0.19041.0`).
- Z108: `adb devices` shows it as `device`; pick it under *Android Local Devices*, F5
  (or `dotnet build src/Clients/UniversalPOS.App -t:Run -f net10.0-android`).

First launch shows **Welcome** → *Start offline* creates the business, store and device locally; Home then shows
"Pending changes to upload: 4" and the API status.

## 6. Release APK (sideload)

The release keystore stays **outside the repo**. Back it up offline; losing it means installed devices can never be updated.

```powershell
keytool -genkeypair -v -keystore D:\secure\universalpos-release.keystore -alias universalpos -keyalg RSA -keysize 4096 -validity 10000
$env:UPOS_ANDROID_KEYSTORE   = "D:\secure\universalpos-release.keystore"
$env:UPOS_ANDROID_KEY_ALIAS  = "universalpos"
$env:UPOS_ANDROID_STORE_PASS = "<store password>"
$env:UPOS_ANDROID_KEY_PASS   = "<key password>"
dotnet publish src/Clients/UniversalPOS.App -f net10.0-android -c Release -p:AndroidPackageFormat=apk
```

Passwords are read by the Android build from the environment (`env:` prefix in the csproj), never written to files.
Install over an existing install with `adb install -r <apk>` or from a USB stick. Never `adb uninstall` or clear data on
a device with real data without the owner's approval. Bump `ApplicationVersion` for every release.

## 7. Tests and migrations

```powershell
dotnet test UniversalPOS.CI.slnf          # everything except the MAUI head (needs Docker running)
dotnet ef migrations add <Name> -p src/Infrastructure/UniversalPOS.Infrastructure.Sqlite   -s src/Infrastructure/UniversalPOS.Infrastructure.Sqlite   -o Persistence/Migrations
dotnet ef migrations add <Name> -p src/Infrastructure/UniversalPOS.Infrastructure.Postgres -s src/Infrastructure/UniversalPOS.Infrastructure.Postgres -o Persistence/Migrations
```

## 8. How the local database is protected (Sprint 01)

- File `universalpos.db` in `FileSystem.AppDataDirectory`, encrypted with **SQLCipher** (`SQLitePCLRaw.bundle_e_sqlcipher`).
- Key: 32 random bytes generated on first run, stored only in MAUI `SecureStorage` (Android Keystore / Windows DPAPI),
  used as a SQLCipher raw key (`x'…'`, no slow passphrase KDF on every connection).
- If the database exists but the key is missing, the app **refuses to start and changes nothing** (it never creates a new
  key over existing data).
- Before applying migrations to an existing database the initializer checkpoints the WAL and copies the file to
  `universalpos.db.<UTC timestamp>.bak` (last 5 kept), then runs `PRAGMA quick_check`.
- `audit_logs` is append-only (SQLite triggers block UPDATE/DELETE) and hash-chained (`hash = SHA-256(prev_hash + entry)`);
  `IAuditChainVerifier` reports the first broken entry.
- `android:allowBackup="false"`, `fullBackupContent="false"` and data-extraction rules exclude all app data from backups.

**Open item for the owner:** `bundle_e_sqlcipher` is a community build of SQLCipher (no 3.x successor yet). Before
commercial distribution, review its licence and consider Zetetic's commercial SQLCipher package (same API).

## 9. Projects and references

See `docs/ARCHITECTURE.md` §2. `UniversalPOS.CI.slnf` is the solution minus the MAUI head, used by the Linux CI job.
Server-only use cases are registered with `AddUniversalPosServerApplication()`, device use cases with
`AddUniversalPosApplication()`.
