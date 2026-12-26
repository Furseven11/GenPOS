# UniversalPOS — Local development (owner's Windows PC)

Everything below runs on the PC and the Z108. Nothing touches the VPS or DNS.
To set up **another PC** (for example the office PC) as a second development machine, see §10.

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

**Device-token signing key (Sprint 02).** The API signs device access tokens with an ES256 key and refuses to
start without one. Generate a dev key once and keep it in user-secrets (never in the repo):

```powershell
cd src/Servers/UniversalPOS.Cloud.Api
$pem = (dotnet run -- admin signing-key generate | Out-String).Trim()
dotnet user-secrets set "Auth:DeviceTokens:SigningKeyPem" "$pem"
```

On the VPS the same value goes in an environment variable (`Auth__DeviceTokens__SigningKeyPem`). Changing the
key signs everyone out of the cloud for up to 10 minutes (devices refresh automatically); it does not unlink them.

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
  If the repo path has a space (e.g. `C:\TindaMate POS`), `-t:Run` fails with MSB3073 / exit code 9009. Build, then start
  the exe directly: `& ".\src\Clients\UniversalPOS.App\bin\Debug\net10.0-windows10.0.19041.0\win-x64\UniversalPOS.App.exe"`.
- Z108: `adb devices` shows it as `device`; pick it under *Android Local Devices*, F5
  (or `dotnet build src/Clients/UniversalPOS.App -t:Run -f net10.0-android`).

First launch shows **Welcome** → *Start offline* creates the business, store, device and the **owner account**
(username, PIN, password) locally, then shows **Sign in**. An install from Sprint 01 opens on **Create the owner
account** instead; its business data is kept.

## 5a. Users, sign-in and approvals (Sprint 02)

- Sign in by tapping your name and entering your PIN (or typing your username: Security settings → Sign-in screen).
  "Use password instead" works for accounts that have a password; a locked-out Owner can always get back in with it.
- **Lock** on Home, or idle for the auto-lock minutes (default 5), shows the lock screen over the current screen.
  "Switch user" signs out.
- A cashier who tries something they may not do sees **Manager approval needed**: a manager types their username
  and PIN on the same screen. Each approval is used once and expires (default 120 seconds).
- Users, Roles, Business and stores, Security settings, Audit log and Cloud account are on Home for users who
  have the permission. Roles chosen on the user screen apply in all of that user's stores.

## 5b. Link the app to your local Cloud API

1. Run the API (section 3) with the signing key set, and point the app at your PC (section 4).
2. Create a one-time code (valid 24 hours by default):

   ```powershell
   cd src/Servers/UniversalPOS.Cloud.Api
   dotnet run -- admin activation-code create --kind link-business --note "owner PC"
   ```

3. In the app, sign in as the owner → **Cloud account** → enter the code and the owner password → **Link business**.
   The screen then shows "Linked". **Check connection with the cloud** refreshes the token and asks the API.
4. A second device joins the same store with a join-branch code:
   `dotnet run -- admin activation-code create --kind join-branch --tenant <BUSINESS-CODE> --branch <STORE-CODE>`,
   then on the new device's first run choose **Link to account**. It then shows the owner's name and username (0.28.0) and asks
   for a PIN and password for this device. The first device must have uploaded once; without an owner in the cloud it asks for a store admin.
5. `dotnet run -- admin device list` shows enrolled devices; `dotnet run -- admin device revoke <device-id> --reason lost`
   removes one. The device keeps its data, shows a warning, and becomes read-only after the grace period
   (Security settings, default 24 hours).

The device's private key stays in the Android Keystore or, on Windows, the current user's CNG key store; the refresh
token is in SecureStorage. Neither is in the SQLite file or the logs.

## 6. Release APK (sideload)

The release keystore stays **outside the repo**. Back it up to two safe places; losing the file or its password means
installed devices can never be updated again (Android only updates an app signed with the same key).

```powershell
cd C:\dev\GenPOS; git pull
# Once only: creates %USERPROFILE%\TindahanMate-keys\universalpos-release.keystore (keytool asks for a password twice)
powershell -ExecutionPolicy Bypass -File build\android\New-AndroidKeystore.ps1
# Every release: asks for the password, builds and signs
powershell -ExecutionPolicy Bypass -File build\android\Build-AndroidApk.ps1
```

Output: `artifacts\android\TindahanMatePOS-<version>-android.apk` (git-ignored) and its SHA-256. The script keeps the
password only in its own PowerShell process; the csproj reads it with the `env:` prefix, so it never reaches a file
or a build log. CI builds the Release APK only as a check and never uploads it (it is signed with a throwaway key).

Install from a USB stick (open the APK in the file manager, allow *Install unknown apps*) or with
`adb install -r <apk>` (`-r` keeps app data). A device that already has a **Debug** build (signed with the PC's debug
key) refuses the release APK as an update: it must be uninstalled first, which deletes its data. Only do that on a
test device with test data, and never `adb uninstall` or clear data on a device with real data without the owner's
approval. Bump `ApplicationVersion` (and `ApplicationDisplayVersion`) for every release.

## 6b. Windows installer (test installs, no paid certificate)

**Approach:** a self-contained, *unpackaged* Release publish (bundles .NET 10 and the Windows App SDK runtime, so
nothing else needs installing) wrapped in an **Inno Setup 6** installer (free). Files: `build/windows/TindahanMatePOS.iss`
and `build/windows/Build-WindowsInstaller.ps1`.

Why not MSIX yet: an MSIX keeps the app's data in its package folder, and Windows **deletes that folder when the app
is uninstalled**, so a reinstall would lose the local database. MSIX also needs a trusted signing certificate even
for test installs. The unpackaged app keeps its data in `%LOCALAPPDATA%`, outside the install folder, and the
installer never touches it. Signed MSIX (or an Authenticode-signed installer) stays the Phase 10 plan
(docs/DEPLOYMENT.md); moving to MSIX will then need a one-time copy of the data into the package folder.

### Build the installer (once per version)

```powershell
winget install --id JRSoftware.InnoSetup -e          # one time; then open a NEW PowerShell window
cd C:\dev\GenPOS
git pull
powershell -ExecutionPolicy Bypass -File build\windows\Build-WindowsInstaller.ps1
```

Output: `artifacts\windows\TindahanMatePOS-Setup-<version>-win-x64.exe` (git-ignored) and its SHA-256. The version is
`ApplicationDisplayVersion` from the app's csproj; bump it (and `ApplicationVersion`) for each release.

### Install, update, uninstall

- Run the setup exe. It is not signed yet, so SmartScreen shows *Windows protected your PC*: click **More info →
  Run anyway**. No admin rights needed: it installs for the current user in `%LOCALAPPDATA%\Programs\TindahanMate POS`
  (choose *Install for all users* in the first dialog to use `C:\Program Files\TindahanMate POS` instead).
- Start menu entry **TindahanMate POS**, optional desktop icon. CI also uploads the installer as a build artifact
  (*TindahanMatePOS-Setup-win-x64*, kept 14 days) on every push.
- **Update:** run the newer setup exe over the old one. It closes TindahanMate POS if it is running, replaces the program
  files and keeps all data. The app backs up the database itself before applying migrations (§8).
- **Uninstall** (Settings → Apps) removes only the program files. The data stays, and reinstalling picks it up again.
- To copy the installer to another PC, use a USB stick; the data on that PC starts empty (each PC is its own device).

### Where the data lives

`%LOCALAPPDATA%\<publisher>\<package name>\Data\universalpos.db` (plus `.bak` copies), with the DPAPI-protected
SecureStorage file in the sibling `Settings` folder. Find it with:

```powershell
Get-ChildItem $env:LOCALAPPDATA -Recurse -Filter universalpos.db -ErrorAction SilentlyContinue | Select-Object FullName
```

The folder name comes from the app project's identity, so the Visual Studio Debug build and the installed app use
**the same database**; don't run both at the same time. Don't rename the app assembly or set `<Company>` in the
csproj, or the app would look in a new, empty folder. The key is tied to the Windows user account (DPAPI): copying
the `Data` folder to another PC or user does not make it readable there, by design.

Release builds ignore `appsettings.local.json` and point at `https://pos.fourseventechnology.com/`, which is not live
yet, so Home shows the API as unreachable. Selling offline is unaffected.

## 6c. App updates ("Update available" on every device)

From the first build that contains it, the app checks for updates by itself. Devices that run an older build (0.13.0
and earlier) need that one build installed by hand; after that, they get the notice.

**How it works on a device**

- When the device is online, the app reads `https://pos.fourseventechnology.com/updates/manifest.json` about 20 seconds
  after it starts, then every 6 hours, and again when the internet comes back. Offline, it does nothing.
- If the manifest has a **newer** version for that platform, Home shows *Update available: version X* with **Install
  update** and **Later**. *Settings › App updates* shows the status and has **Check for updates now**.
- **Install update** downloads the file, checks its SHA-256 and size against the manifest (a mismatch is deleted, never
  opened), and then:
  - **Windows**: runs the setup silently. The app closes, the setup installs over it (same folder, data untouched) and
    opens the app again.
  - **Android**: opens Android's installer and the user taps **Install**. The first time, Android asks to allow
    *Install unknown apps* for TindahanMate POS (the app opens that setting). Android only accepts an APK signed with
    the same release key, so **always build releases with the one keystore** (§6).
- Never a downgrade, https only in release builds, and selling is never blocked. `minVersion` in the manifest turns
  the banner into *Update required* (it cannot be dismissed with Later), but the app keeps working.

**Publishing a release (office PC): one command**

```powershell
cd "C:\TindaMate POS"
Set-ExecutionPolicy -Scope Process Bypass
git pull
.\build\release\Publish-Release.ps1 -Version 0.16.0 -Notes "What changed, in one line"
```

It bumps the version (ApplicationDisplayVersion = 0.16.0, ApplicationVersion + 1), builds the APK (asks the keystore
password once, at the start) and the Windows setup, writes `manifest.json`, uploads to the server over an encrypted
connection (installers first, `manifest.json` last, each file renamed into place only when complete), then downloads
the manifest and the installers back over https and checks their SHA-256. Commit and push the version bump afterwards.
The first time, run `-Setup` once (§6d).

| Option | Use |
|---|---|
| `-Platform android` / `-Platform windows` | Release one platform; the other keeps its entry on the server |
| `-SkipBuild` | Upload installers you already built for the current version |
| `-NoUpload` | Build and prepare `artifacts\updates` only (upload by hand as before) |
| `-MinVersion 0.15.0` | Older devices see *Update required* |
| `-RemoveOld` | After upload, list old installers on the server and delete them after you confirm |
| `-SkipDownloadCheck` | Skip downloading the installers back (the manifest is still checked) |
| `-AllowDirty` / `-Force` | Release with uncommitted changes / re-upload a version the server already has (avoid both) |

The script stops if there are uncommitted changes (other than the version bump), or if the version is not newer than
the one on the server. The manual steps still work: the three build scripts, then
`.\build\updates\New-UpdateManifest.ps1 -Notes "..."`, then upload `artifacts\updates\` by hand (installers first,
`manifest.json` last).

**Hosting until the VPS exists: Hostinger shared hosting (owner's choice, Dec 15, 2026)**

One time, in Hostinger hPanel:

1. *Domains › Subdomains*: create `pos` on `fourseventechnology.com` (document root e.g. `public_html/pos`).
2. *Security › SSL*: make sure `pos.fourseventechnology.com` has an active SSL certificate (Hostinger's free one) and
   that `https://pos.fourseventechnology.com/` opens without a warning. The app refuses plain http.
3. *Files › File Manager*: inside the subdomain's folder create `updates`, and upload the contents of
   `artifacts\updates\` (turn on "show hidden files" to see `.htaccess`). If a large file fails in the browser, use
   FileZilla (free) with the FTP account from *Files › FTP Accounts*.

When the VPS takes over in the cloud phase, `pos` points to the VPS and the same `/updates/` folder is served there
(docs/DEPLOYMENT.md), so the app needs no change.

**Testing before a real release:** in a Debug build, put `"UpdateManifestUrl": "http://<PC LAN IP>:8080/manifest.json"`
in `appsettings.local.json`, run `python -m http.server 8080` in `artifacts\updates`, and use *Check for updates now*.
Debug builds allow http for this; release builds never do. (On Android, the Debug network config must allow that host.)

## 6c-2. The Beta app: test every update before it goes live

`-Beta` on the build and release scripts makes a second app that installs beside the live one, with its own data and server.
Never build it by changing the live identity: see [BETA.md](BETA.md) for the steps, the sample store and the Beta server.
In Visual Studio the live app is built as always; for a Beta debug build use
`dotnet build src/Clients/UniversalPOS.App -t:Run -f net10.0-android -p:Beta=true`.

## 6d. Secure upload to Hostinger (one-time setup)

`Publish-Release.ps1` never uses plain FTP. It needs the free WinSCP: `winget install --id WinSCP.WinSCP -e`, then
open a new PowerShell.

**1. A separate FTP account that can only reach the updates folder** (hPanel, website `fourseventechnology.com`):

1. *Files › FTP Accounts*, section *Create a new FTP account*.
2. **Directory**: the updates folder of the subdomain, `public_html/pos/updates` (the folder you see in File Manager as
   `public_html/pos/updates`; use the folder picker if hPanel shows one).
3. **Username**: e.g. `tmupdates`. **Password**: *Generate password* (long and random), copy it once.
4. *Create*. Note the **FTP IP (hostname)** and the full username hPanel shows for the new account (it may add a
   prefix, e.g. `u123456789.tmupdates`).

If that password ever leaks, the worst case is the updates folder, not the website or e-mail, and devices still refuse
any file whose SHA-256 does not match the manifest. (Someone who can change the manifest could still publish a bad
file, so keep the password private; signing the manifest itself is planned with device licensing.)

**2. Save the connection on the office PC**

```powershell
.\build\release\Publish-Release.ps1 -Setup
```

Answer `ftps`, the FTP IP, port `21`, the new username and folder `/`. The script shows the server's TLS certificate
fingerprint: do this on the office network (not public Wi-Fi) and type `y`. It then asks the password, offers to save
it encrypted for your Windows user (Windows DPAPI, `%APPDATA%\TindahanMate\release\upload.secret`), connects and lists
the folder; you should see `manifest.json` and the 0.14.0 installers. The settings file (`upload.json`, no password
inside) is in the same folder, outside the repo.

- **If FTPS is refused** (the script says the server did not accept TLS): do not use plain FTP. Use SFTP instead:
  *Advanced › SSH Access* › Enable (Premium plan or higher), then `-Setup` with `sftp`, the SSH IP, port `65002` and the
  SSH username/password shown there. Compare the fingerprint with hPanel's host key fingerprint before typing `y`.
  Note that SFTP logs in with the main hosting account (not limited to one folder), so keep that password saved only on
  the office PC.
- **"Server's identity does not match"**: the certificate or host key changed. That is normal after Hostinger renews
  its certificate, but it is also what an interception looks like. Check from a trusted network (or ask Hostinger
  support), then run `-Setup` again.
- **Forget the saved password**: `.\build\release\Publish-Release.ps1 -ForgetPassword`. Change it in hPanel any time;
  the script then asks for the new one.
- Nothing secret goes into the repo, the command line, a log or the console. Never paste the password into a chat.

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

## 10. A second development PC (office PC)

The home PC (`C:\dev\GenPOS`) stays the main machine: it holds the Android **release key** and the real test data.
The office PC gets its own copy of the code from GitHub and starts with a **fresh, empty database**. Nothing from
the home PC's database is copied. GitHub is the only link between the two PCs.

Every tool below is free. Visual Studio Community is free for individuals and small teams. Docker Desktop is free for
personal use and small businesses (fewer than 250 employees and under USD 10 million a year).

### 10.1 Install the tools (once, about 1 to 2 hours, mostly downloads)

Open **PowerShell** (normal user, not admin) and run these one at a time. Windows may ask for admin approval
(UAC); click *Yes*. If `winget` is missing, install *App Installer* from the Microsoft Store first.

```powershell
winget install --id Git.Git -e                                  # Git for Windows (includes Git Credential Manager)
winget install --id Microsoft.DotNet.SDK.10 -e                  # .NET 10 SDK
winget install --id Microsoft.OpenJDK.21 -e                     # Java 21, needed to build Android
winget install --id Microsoft.VisualStudio.Community -e         # Visual Studio 2026 Community
winget install --id JRSoftware.InnoSetup -e                     # only if you will build the Windows installer here
winget install --id Docker.DockerDesktop -e                     # optional, see 10.5
```

Then:

1. Open **Visual Studio Installer** → *Modify* Visual Studio 2026 Community → tick the workloads
   **.NET Multi-platform App UI development**, **ASP.NET and web development** and **.NET desktop development** →
   *Modify*. On the *Individual components* tab make sure **Android SDK setup** is ticked (it usually is with MAUI).
2. **Close every PowerShell window and open a new one**, so the new `PATH` is picked up. Then check:

   ```powershell
   git --version
   dotnet --list-sdks          # must show a 10.0.1xx line
   dotnet workload list        # must show maui (if not: dotnet workload install maui)
   java -version               # must show 21
   ```

3. **Android SDK.** Use the same folder as on the home PC so the scripts find it: `C:\Android\sdk`.
   In Visual Studio: *Tools → Options → Xamarin / .NET MAUI → Android Settings*: set *Android SDK Location* to
   `C:\Android\sdk` and *Java Development Kit Location* to the Microsoft JDK 21 folder
   (`C:\Program Files\Microsoft\jdk-21...`). Then *Tools → Android → Android SDK Manager* installs the missing parts.
   From the command line the repo can do it for you after cloning (10.2):

   ```powershell
   dotnet build src/Clients/UniversalPOS.App -t:InstallAndroidDependencies -f net10.0-android `
     -p:AndroidSdkDirectory=C:\Android\sdk -p:AcceptAndroidSDKLicenses=True
   ```

   Set the environment variables once so every tool agrees (new PowerShell window afterwards):

   ```powershell
   [Environment]::SetEnvironmentVariable('ANDROID_HOME', 'C:\Android\sdk', 'User')
   [Environment]::SetEnvironmentVariable('JAVA_HOME', (Get-ChildItem 'C:\Program Files\Microsoft' -Directory -Filter 'jdk-21*' | Select-Object -First 1).FullName, 'User')
   ```

4. Tell Git who you are (same name and email as on the home PC):

   ```powershell
   git config --global user.name  "Your Name"
   git config --global user.email "you@example.com"
   ```

### 10.2 Get the code

```powershell
mkdir C:\dev -Force; cd C:\dev
git clone https://github.com/Furseven11/GenPOS.git
cd GenPOS
git checkout claude/project-thread-tv2ygc     # the current working branch (pull request 3, Sprint 02 to 08d)
dotnet tool restore                            # installs dotnet-ef for migrations
```

The repo is private, so the first `git clone` opens a browser window: **sign in to GitHub** as `Furseven11` and allow
*Git Credential Manager*. It remembers the sign-in, so later pulls and pushes don't ask again. Do not put a password or
token in a file or in the clone URL.

The working branch changes when a pull request is merged. If unsure which one is current, ask Claude, or run
`git fetch` and `git branch -r` to list them, then `git checkout <branch>`.

### 10.3 Build and run on Windows

Open `C:\dev\GenPOS\UniversalPOS.slnx` in Visual Studio, pick **UniversalPOS.App** as the startup project and
**Windows Machine** as the target, press **F5**. Or from PowerShell:

```powershell
cd C:\dev\GenPOS
dotnet build src/Clients/UniversalPOS.App -f net10.0-windows10.0.19041.0
dotnet build src/Clients/UniversalPOS.App -t:Run -f net10.0-windows10.0.19041.0
```

(Build first, then Run: `-t:Run` on its own only starts the previous build.)

The first launch shows **Welcome**. Choose **Start offline** and create a test business, store and owner account.
This is a separate device with its own empty database in `%LOCALAPPDATA%` on the office PC (§6b *Where the data
lives*). It never mixes with the home PC's data. Use made-up test data here.

If the app closes on start, read `%LOCALAPPDATA%\UniversalPOS\crash.log`.

Tests (need Docker running for the PostgreSQL ones, see 10.5):

```powershell
dotnet test UniversalPOS.CI.slnf
```

### 10.4 Debug APK for a phone or the Z108

A **debug** APK needs no release key. Visual Studio signs it with a debug key that it creates by itself on each PC.

- Phone or Z108 on USB with USB debugging on: `adb devices` must list it as `device`. In Visual Studio pick it under
  *Android Local Devices* and press **F5**. Or:
  `dotnet build src/Clients/UniversalPOS.App -t:Run -f net10.0-android`
- APK file to copy by USB stick:

  ```powershell
  dotnet build src/Clients/UniversalPOS.App -f net10.0-android -c Debug
  Get-ChildItem src\Clients\UniversalPOS.App\bin\Debug\net10.0-android -Filter *-Signed.apk
  ```

**Watch out: each PC has a different debug key.** A phone that has a debug build from the home PC refuses a debug build
from the office PC as an update ("App not installed" / `INSTALL_FAILED_UPDATE_INCOMPATIBLE`). The only way round it
is to uninstall, which deletes that phone's data. Two safe choices:

- Use a different test phone at the office, or
- Copy the home PC's debug key so both PCs sign debug builds the same way. It is the file
  `%LOCALAPPDATA%\Xamarin\Mono for Android\debug.keystore` on the home PC. Copy it by USB stick to the same folder on
  the office PC (create the folder if needed) **before** the first Android build there. The debug key is not secret,
  but still keep it out of the repo.

Never use a debug build on a device with real business data.

### 10.5 Docker and the Cloud API (optional at the office)

The app itself (selling, products, stock, reports) runs fully **without Docker**. Docker is only needed to run the local
Cloud API (to test *Link to account*) and the PostgreSQL integration tests.

If you want them on the office PC: install Docker Desktop (it turns on WSL 2; restart when asked), then follow §2 and
§3 on this PC. Create a **new** container and choose a new dev-only password; the office database starts empty:

```powershell
docker run -d --name upos-pg -e POSTGRES_PASSWORD=<choose-one> -e POSTGRES_DB=universalpos_dev -p 5432:5432 postgres:17-alpine
```

User-secrets (the PostgreSQL connection string and the device-token signing key) are stored per PC in
`%APPDATA%\Microsoft\UserSecrets`, outside the repo, so set them again here as in §2. A fresh signing key is fine
for a fresh dev database. `appsettings.local.json` (§4) is also per PC: put the **office PC's** LAN IP in it.

If the office PC is managed by an IT department, Docker Desktop and WSL 2 may be blocked. Skip them; everything else
still works.

### 10.6 Release key: only for signed release APKs

The release key (`%USERPROFILE%\TindahanMate-keys\universalpos-release.keystore` on the home PC, alias
`universalpos`) is needed **only** to build the signed release APK with `build\android\Build-AndroidApk.ps1` (§6),
the APK that goes onto devices with real business data. Building, running, testing and debug APKs do **not** need it.

- If you never build release APKs at the office, leave the key at home. That is the safest choice.
- If you do want to build release APKs at the office, **copy the same file** from the home PC by USB stick to
  `%USERPROFILE%\TindahanMate-keys\` on the office PC, then run `Build-AndroidApk.ps1` as usual (same password).
  Don't send it by email, chat, or cloud drive, and never put it in the repo.
- **Never run `New-AndroidKeystore.ps1` on the office PC.** It would make a *different* key, and devices that have the
  real app could not install updates signed with it without being wiped. (The script refuses to overwrite an existing
  key, but on a new PC there is nothing to stop it.) There is only ever **one** release key.
- Keep the backups of the key and its password in at least two safe places, as in §6. Losing it means installed
  devices can never be updated again.

### 10.7 Keep both PCs in sync with Git

GitHub holds the code; each PC pulls from it and pushes to it. The database never syncs between PCs.

**When you start work on either PC:**

```powershell
cd C:\dev\GenPOS
git status          # should say "nothing to commit, working tree clean"
git pull            # get the latest changes (from Claude or from the other PC)
```

After a pull that changed packages, Visual Studio restores them on the next build. If a build fails strangely after
a pull, run `dotnet clean` and build again.

**Before you leave that PC (only if you changed files yourself):**

```powershell
git status                          # see what changed
git add -A
git commit -m "Short description of the change"
git push
```

Rules that avoid trouble:

- Pull before you start, push before you leave. Then the other PC is always up to date.
- If `git push` says *rejected* / *fetch first*, the other side has newer commits: run `git pull`, then `git push`
  again. If `git pull` reports a **conflict**, stop and ask Claude rather than guessing.
- Don't commit `appsettings.local.json`, keystores, `.env` files or anything with passwords. `.gitignore` already
  keeps the usual ones out; check `git status` before every commit.
- Claude also pushes to the working branch from the cloud. A `git pull` brings those changes in, so always pull first.
- When a pull request is merged and Claude says the working branch changed, run `git fetch` and
  `git checkout <new branch>` on **both** PCs.

### 10.8 Checklist for the office PC

1. Tools installed and checked (10.1).
2. Repo cloned to `C:\dev\GenPOS`, working branch checked out, `dotnet tool restore` done (10.2).
3. Windows app starts, *Start offline* with test data (10.3).
4. Optional: debug APK on a test phone, debug key copied if the phone was used with the home PC (10.4).
5. Optional: Docker, `upos-pg`, user-secrets, Cloud API (10.5).
6. Release key left at home, or copied (never re-created) if release APKs are built here (10.6).
7. `git pull` at the start and `git push` at the end of each session (10.7).

### 10.9 Making the office PC the main PC

When the office PC becomes the main development PC, move the few things that exist **only on the home PC**.
Everything else is in GitHub or can be created again.

**Must move (by USB stick, never by email, chat, cloud drive or git):**

1. **Android release key**: `%USERPROFILE%\TindahanMate-keys\universalpos-release.keystore` from the home PC to the
   same folder on the office PC, plus its password (from your password manager or wherever you keep it). Check it
   builds: `powershell -ExecutionPolicy Bypass -File build\android\Build-AndroidApk.ps1`. The script prints the
   certificate SHA-256; it must match the one the home PC printed. Keep the key's backups up to date (two safe places).
   Never run `New-AndroidKeystore.ps1` again.
2. **Android debug key** (only if a phone or the Z108 has a *debug* build from the home PC):
   `%LOCALAPPDATA%\Xamarin\Mono for Android\debug.keystore`, to the same folder on the office PC. Without it those
   devices refuse office debug builds and would have to be wiped.
3. **Unpushed work**: on the home PC run `git status` and `git log --branches --not --remotes --oneline`. If either
   shows anything, commit and `git push` it, then `git pull` on the office PC.

**Set up again on the office PC (nothing to copy):**

- Android SDK at `C:\Android\sdk`, JDK 21, `ANDROID_HOME` / `JAVA_HOME` (10.1), and `adb devices` showing the
  phone or Z108 over USB.
- Inno Setup, if you build the Windows installer here (§6b).
- Docker Desktop, a new `upos-pg` container, user-secrets and a new device-token signing key (10.5, §2). The dev
  cloud database starts empty; that is fine.
- `appsettings.local.json` with the office PC's LAN IP (§4), if you test *Link to account* from a device.

**Not moved on purpose:** the home PC's app database (test data). The office PC starts fresh. Devices that already
have the **release** APK keep working and keep updating, because the release key is the same file.

**After the switch:** the home PC can stay as the second PC (just `git pull` before using it), or you can remove the
release key from it once the office copy and two backups are confirmed.
